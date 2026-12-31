using FFmpeg.AutoGen;
using SDrawLink.Common;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Video;

public static unsafe class FFmpegLoader
{
    private static bool _done;
    public static string? Error { get; private set; }

    /// <summary>Carica le DLL di FFmpeg (avcodec-62.dll ecc.) dalla cartella del programma.</summary>
    public static bool EnsureLoaded()
    {
        if (_done) return Error == null;
        _done = true;
        try
        {
            ffmpeg.RootPath = AppContext.BaseDirectory;
            uint v = ffmpeg.avcodec_version();
            Log.Info($"FFmpeg caricato: avcodec {v >> 16}.{(v >> 8) & 0xFF}.{v & 0xFF}");
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
            return true;
        }
        catch (Exception ex)
        {
            Error = Tr("Librerie FFmpeg non trovate accanto al programma (avcodec-62.dll). Reinstalla S-DrawLink.");
            Log.Error("Caricamento FFmpeg fallito", ex);
            return false;
        }
    }

    public static string ErrorText(int err)
    {
        byte* buf = stackalloc byte[256];
        ffmpeg.av_strerror(err, buf, 256);
        return new string((sbyte*)buf);
    }

    /// <summary>Thread da dedicare alla conversione colore/ridimensionamento.</summary>
    public static int ScaleThreads => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
}

public sealed class EncoderOptions
{
    /// <summary>"auto" oppure il nome di un encoder FFmpeg (h264_nvenc, h264_qsv, h264_amf, h264_mf, libx264).</summary>
    public string Encoder { get; set; } = "auto";
    /// <summary>"auto" = 4:4:4 quando l'encoder lo permette; "420" = sempre 4:2:0 (più leggero).</summary>
    public string Chroma { get; set; } = "auto";
    public int MaxFps { get; set; } = 60;
    /// <summary>-1 = automatica (adattata allo schermo del Surface), 0 = nativa del monitor, altrimenti larghezza massima.</summary>
    public int MaxWidth { get; set; } = -1;
    /// <summary>Banda massima in Mbit/s; 0 = automatica in base al collegamento.</summary>
    public int BitrateMbps { get; set; }
    /// <summary>"auto", "latency" (decodifica con la GPU del Surface, 4:2:0) o "quality" (4:4:4, decodifica col processore).</summary>
    public string Priority { get; set; } = "auto";
}

/// <summary>Cosa il PC vorrebbe ottenere per questa sessione.</summary>
public readonly record struct EncoderRequest(bool Prefer444, bool PreferHevc);

public readonly record struct EncodedPacket(byte[] Data, bool Key, double EncodeMs);

/// <summary>Una combinazione da provare: encoder + campionamento del colore.</summary>
public readonly record struct EncoderCandidate(string Name, bool Full444)
{
    public bool Hevc => Name.StartsWith("hevc", StringComparison.Ordinal);
    /// <summary>Produttore: nvenc, qsv, amf, mf, x264.</summary>
    public string Vendor => Name == "libx264" ? "x264" : Name[(Name.IndexOf('_') + 1)..];
}

/// <summary>
/// Codifica H.264 per lo schermo di un PC:
/// - qualità costante con un tetto di banda (non bitrate fisso), così l'immagine resta nitida;
/// - 4:4:4 quando possibile, per testi e linee sottili senza sbavature di colore;
/// - nessun B-frame e nessun lookahead: un fotogramma in ingresso, un fotogramma in uscita;
/// - fette multiple, così il Surface può decodificare in parallelo.
/// </summary>
public sealed unsafe class VideoEncoder : IDisposable
{
    public static readonly string[] H264 = { "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf", "libx264" };
    public static readonly string[] Hevc = { "hevc_nvenc", "hevc_qsv", "hevc_amf", "hevc_mf" };

    private AVCodecContext* _ctx;
    private AVFrame* _frame;   // destinazione YUV
    private AVFrame* _src;     // involucro dei pixel BGRA catturati (non possiede memoria)
    private AVPacket* _pkt;
    private SwsContext* _sws;
    private bool _forceKey = true;

    public string Name { get; private set; } = "";
    public bool Full444 { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int SourceWidth { get; private set; }
    public int SourceHeight { get; private set; }
    public int CapMbps { get; private set; }

    public bool IsHevc => Name.StartsWith("hevc", StringComparison.Ordinal);
    public string Label => $"{Name} {(Full444 ? "4:4:4" : "4:2:0")}";

    /// <summary>Ordine di prova degli encoder in base a preferenze e richiesta della sessione.</summary>
    public static List<EncoderCandidate> Plan(EncoderOptions opt, EncoderRequest req)
    {
        var list = new List<EncoderCandidate>();
        bool allow444 = opt.Chroma != "420";
        if (allow444 && req.Prefer444)
        {
            // 4:4:4 hardware: NVENC. x264 4:4:4 solo se scelto a mano (in software pesa troppo).
            list.Add(new("h264_nvenc", true));
            if (opt.Encoder == "libx264") list.Add(new("libx264", true));
        }
        var names = req.PreferHevc ? Hevc.Concat(H264) : H264.Concat(Hevc);
        foreach (var n in names) list.Add(new(n, false));
        if (opt.Encoder is "auto" or "" or null) return list;
        // Prima i candidati del produttore scelto (NVIDIA, Intel…), poi gli altri come riserva.
        string vendor = new EncoderCandidate(opt.Encoder, false).Vendor;
        return list.Where(c => c.Vendor == vendor).Concat(list.Where(c => c.Vendor != vendor)).ToList();
    }

    public static VideoEncoder? Create(int srcW, int srcH, int dstW, int dstH, int capMbps, EncoderOptions opt, EncoderRequest req)
    {
        if (!FFmpegLoader.EnsureLoaded()) return null;
        foreach (var cand in Plan(opt, req))
        {
            var enc = new VideoEncoder();
            if (enc.TryOpen(cand, srcW, srcH, dstW & ~1, dstH & ~1, capMbps, opt.MaxFps)) return enc;
            enc.Dispose();
        }
        Log.Error("Nessun encoder video disponibile");
        return null;
    }

    /// <summary>
    /// Dimensione del video da inviare: con "automatica" si adatta allo schermo del Surface
    /// (riduce sul PC se il monitor è più grande, altrimenti invia la risoluzione nativa).
    /// </summary>
    public static (int W, int H) TargetSize(int srcW, int srcH, int maxWidth, int clientW, int clientH)
    {
        double s = 1;
        if (maxWidth < 0 && clientW > 0 && clientH > 0)
            s = Math.Min(1.0, Math.Min(clientW / (double)srcW, clientH / (double)srcH));
        else if (maxWidth > 0 && srcW > maxWidth)
            s = maxWidth / (double)srcW;
        int w = (int)Math.Round(srcW * s), h = (int)Math.Round(srcH * s);
        return (Math.Max(64, w) & ~1, Math.Max(64, h) & ~1);
    }

    private bool TryOpen(EncoderCandidate cand, int srcW, int srcH, int w, int h, int capMbps, int fps)
    {
        string name = cand.Name;
        AVCodec* codec = ffmpeg.avcodec_find_encoder_by_name(name);
        if (codec == null) return false;

        var supported = SupportedFormats(codec);
        AVPixelFormat pixFmt;
        if (cand.Full444)
        {
            if (!supported.Contains(AVPixelFormat.AV_PIX_FMT_YUV444P)) return false;
            pixFmt = AVPixelFormat.AV_PIX_FMT_YUV444P;
        }
        else pixFmt = supported.Contains(AVPixelFormat.AV_PIX_FMT_NV12) ? AVPixelFormat.AV_PIX_FMT_NV12 : AVPixelFormat.AV_PIX_FMT_YUV420P;

        long cap = Math.Max(4, capMbps) * 1_000_000L;
        _ctx = ffmpeg.avcodec_alloc_context3(codec);
        _ctx->width = w;
        _ctx->height = h;
        _ctx->pix_fmt = pixFmt;
        _ctx->time_base = new AVRational { num = 1, den = 1000 };
        _ctx->framerate = new AVRational { num = fps, den = 1 };
        _ctx->gop_size = fps * 30;            // i fotogrammi chiave si chiedono quando servono
        _ctx->max_b_frames = 0;
        _ctx->slices = 4;                     // il Surface decodifica le 4 fette in parallelo
        _ctx->bit_rate = cap / 2;
        _ctx->rc_max_rate = cap;
        // Buffer di circa 6 fotogrammi: lascia spazio ai cambi di schermata senza degradare l'immagine.
        _ctx->rc_buffer_size = (int)Math.Min(int.MaxValue, cap * 6 / Math.Max(1, fps));
        _ctx->thread_count = name == "libx264" ? Math.Min(8, Environment.ProcessorCount) : 1;
        _ctx->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        _ctx->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        _ctx->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        _ctx->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;

        void* p = _ctx->priv_data;
        switch (name)
        {
            case "h264_nvenc":
            case "hevc_nvenc":
                // p3 + ultra low latency: qualità molto migliore di p1, ritardo comunque di pochi ms.
                Set(p, "preset", "p3"); Set(p, "tune", "ull"); Set(p, "rc", "vbr");
                Set(p, "cq", "20"); Set(p, "zerolatency", "1"); Set(p, "delay", "0");
                Set(p, "forced-idr", "1"); Set(p, "rc-lookahead", "0");
                if (cand.Full444) Set(p, "profile", name == "h264_nvenc" ? "high444p" : "rext");
                break;
            case "h264_qsv":
            case "hevc_qsv":
                Set(p, "preset", "faster"); Set(p, "async_depth", "1"); Set(p, "look_ahead", "0");
                Set(p, "low_delay_brc", "1"); Set(p, "forced_idr", "1");
                break;
            case "h264_amf":
            case "hevc_amf":
                Set(p, "usage", "lowlatency"); Set(p, "quality", "balanced"); Set(p, "rc", "vbr_peak");
                Set(p, "forced_idr", "1");
                break;
            case "h264_mf":
            case "hevc_mf":
                Set(p, "hw_encoding", "1"); Set(p, "scenario", "display_remoting"); Set(p, "rate_control", "u_vbr");
                break;
            case "libx264":
                Set(p, "preset", Environment.ProcessorCount >= 8 ? "superfast" : "ultrafast");
                Set(p, "tune", "zerolatency"); Set(p, "crf", "21"); Set(p, "forced-idr", "1");
                if (cand.Full444) Set(p, "profile", "high444");
                break;
        }

        int r = ffmpeg.avcodec_open2(_ctx, codec, null);
        if (r < 0)
        {
            Log.Info($"Encoder {name} {(cand.Full444 ? "4:4:4" : "4:2:0")} non disponibile: {FFmpegLoader.ErrorText(r)}");
            return false;
        }

        _frame = ffmpeg.av_frame_alloc();
        _frame->format = (int)pixFmt;
        _frame->width = w;
        _frame->height = h;
        _frame->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        _frame->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        _frame->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        _frame->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
        if (ffmpeg.av_frame_get_buffer(_frame, 64) < 0) return false;

        _src = ffmpeg.av_frame_alloc();
        _src->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
        _src->width = srcW;
        _src->height = srcH;
        _src->color_range = AVColorRange.AVCOL_RANGE_JPEG;
        _src->colorspace = AVColorSpace.AVCOL_SPC_RGB;
        _src->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        _src->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_IEC61966_2_1;

        // Conversione BGRA → YUV (BT.709) multi-thread; bicubico se serve ridimensionare.
        _sws = ffmpeg.sws_alloc_context();
        if (_sws == null) return false;
        _sws->flags = (uint)(SwsFlags.SWS_BICUBIC | SwsFlags.SWS_ACCURATE_RND);
        _sws->threads = FFmpegLoader.ScaleThreads;

        _pkt = ffmpeg.av_packet_alloc();
        Name = name;
        Full444 = cand.Full444;
        Width = w; Height = h;
        SourceWidth = srcW; SourceHeight = srcH;
        CapMbps = capMbps;
        Log.Info($"Encoder {Label} aperto: {srcW}x{srcH} → {w}x{h}, tetto {capMbps} Mbit/s, {fps} fps");
        return true;
    }

    private static HashSet<AVPixelFormat> SupportedFormats(AVCodec* codec)
    {
        var set = new HashSet<AVPixelFormat>();
        void* cfg = null;
        int n = 0;
        if (ffmpeg.avcodec_get_supported_config(null, codec, AVCodecConfig.AV_CODEC_CONFIG_PIX_FORMAT, 0, &cfg, &n) >= 0 && cfg != null)
        {
            var fmts = (AVPixelFormat*)cfg;
            for (int i = 0; i < n; i++) set.Add(fmts[i]);
        }
        return set;
    }

    private static void Set(void* obj, string key, string value) => ffmpeg.av_opt_set(obj, key, value, 0);

    public void ForceKeyframe() => _forceKey = true;

    /// <summary>Codifica un'immagine BGRA (puntatore e passo di riga) e restituisce i pacchetti prodotti.</summary>
    public List<EncodedPacket> Encode(byte* bgra, int pitch, double timestampMs)
    {
        double t0 = Clock.Ms;
        var output = new List<EncodedPacket>(1);
        if (ffmpeg.av_frame_make_writable(_frame) < 0) return output;

        _src->data[0u] = bgra;
        _src->linesize[0u] = pitch;
        int r = ffmpeg.sws_scale_frame(_sws, _frame, _src);
        _src->data[0u] = null;
        if (r < 0) { Log.Warn("sws_scale_frame (codifica): " + FFmpegLoader.ErrorText(r)); return output; }

        _frame->pts = (long)timestampMs;
        if (_forceKey)
        {
            _frame->pict_type = AVPictureType.AV_PICTURE_TYPE_I;
            _frame->flags |= ffmpeg.AV_FRAME_FLAG_KEY;
            _forceKey = false;
        }
        else
        {
            _frame->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE;
            _frame->flags &= ~ffmpeg.AV_FRAME_FLAG_KEY;
        }

        r = ffmpeg.avcodec_send_frame(_ctx, _frame);
        if (r < 0) { Log.Warn("avcodec_send_frame: " + FFmpegLoader.ErrorText(r)); return output; }

        while (true)
        {
            r = ffmpeg.avcodec_receive_packet(_ctx, _pkt);
            if (r == ffmpeg.AVERROR(ffmpeg.EAGAIN) || r == ffmpeg.AVERROR_EOF) break;
            if (r < 0) { Log.Warn("avcodec_receive_packet: " + FFmpegLoader.ErrorText(r)); break; }
            var data = new byte[_pkt->size];
            new ReadOnlySpan<byte>(_pkt->data, _pkt->size).CopyTo(data);
            output.Add(new EncodedPacket(data, (_pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0, Clock.Ms - t0));
            ffmpeg.av_packet_unref(_pkt);
        }
        return output;
    }

    public void Dispose()
    {
        if (_sws != null) { var s = _sws; ffmpeg.sws_free_context(&s); _sws = null; }
        if (_src != null) { var f = _src; f->data[0u] = null; ffmpeg.av_frame_free(&f); _src = null; }
        if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); _frame = null; }
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        if (_ctx != null) { var c = _ctx; ffmpeg.avcodec_free_context(&c); _ctx = null; }
    }
}
