using FFmpeg.AutoGen;
using SDrawLink.Common;

namespace SDrawLink.Video;

/// <summary>
/// Decodifica H.264/HEVC a bassa latenza e converte in BGRA alla dimensione richiesta.
/// Se possibile usa la GPU del Surface (D3D11VA, solo 4:2:0); il 4:4:4 si decodifica col processore.
/// Se la GPU non supporta il flusso, FFmpeg ripiega da solo sulla decodifica software.
/// </summary>
public sealed unsafe class VideoDecoder : IDisposable
{
    private AVCodecContext* _ctx;
    private AVFrame* _frame;
    private AVFrame* _swFrame;   // copia in memoria del fotogramma decodificato dalla GPU
    private AVFrame* _dst;       // involucro del buffer BGRA della UI (non possiede memoria)
    private AVPacket* _pkt;
    private SwsContext* _sws;
    private AVBufferRef* _hwDevice;
    private int _lastDstW, _lastDstH;

    public int VideoWidth { get; private set; }
    public int VideoHeight { get; private set; }
    public string CodecName { get; private set; } = "";
    /// <summary>True se l'ultimo fotogramma è stato decodificato dalla GPU.</summary>
    public bool HardwareActive { get; private set; }

    /// <summary>Verifica se sul dispositivo si può creare un decoder video D3D11 (GPU).</summary>
    public static bool ProbeHardware()
    {
        if (!FFmpegLoader.EnsureLoaded()) return false;
        AVBufferRef* dev = null;
        int r = ffmpeg.av_hwdevice_ctx_create(&dev, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0);
        if (dev != null) ffmpeg.av_buffer_unref(&dev);
        Log.Info(r >= 0 ? "Decodifica con la GPU disponibile (D3D11VA)" : "Decodifica con la GPU non disponibile: " + FFmpegLoader.ErrorText(r));
        return r >= 0;
    }

    /// <param name="codecName">"h264" o "hevc".</param>
    /// <param name="useHardware">Prova la decodifica con la GPU.</param>
    public static VideoDecoder? Create(string codecName, bool useHardware)
    {
        if (!FFmpegLoader.EnsureLoaded()) return null;
        var d = new VideoDecoder { CodecName = codecName };
        var id = codecName == "hevc" ? AVCodecID.AV_CODEC_ID_HEVC : AVCodecID.AV_CODEC_ID_H264;
        AVCodec* codec = ffmpeg.avcodec_find_decoder(id);
        if (codec == null) { Log.Error($"Decoder {codecName} non trovato"); return null; }
        d._ctx = ffmpeg.avcodec_alloc_context3(codec);
        d._ctx->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        d._ctx->flags2 |= ffmpeg.AV_CODEC_FLAG2_FAST;
        // Thread a fette: nessun ritardo aggiuntivo. Il PC codifica 4 fette per fotogramma.
        d._ctx->thread_type = ffmpeg.FF_THREAD_SLICE;
        d._ctx->thread_count = Math.Clamp(Environment.ProcessorCount, 1, 4);

        if (useHardware)
        {
            AVBufferRef* dev = null;
            if (ffmpeg.av_hwdevice_ctx_create(&dev, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0) >= 0)
            {
                d._hwDevice = dev;
                // Con hw_device_ctx impostato, FFmpeg sceglie da solo il formato GPU e ripiega sul software se non va.
                d._ctx->hw_device_ctx = ffmpeg.av_buffer_ref(dev);
            }
        }

        int r = ffmpeg.avcodec_open2(d._ctx, codec, null);
        if (r < 0) { Log.Error("Apertura decoder: " + FFmpegLoader.ErrorText(r)); d.Dispose(); return null; }
        d._frame = ffmpeg.av_frame_alloc();
        d._swFrame = ffmpeg.av_frame_alloc();
        d._dst = ffmpeg.av_frame_alloc();
        d._pkt = ffmpeg.av_packet_alloc();
        d._sws = ffmpeg.sws_alloc_context();
        d._sws->threads = FFmpegLoader.ScaleThreads;
        d._sws->flags = (uint)(SwsFlags.SWS_BICUBIC | SwsFlags.SWS_ACCURATE_RND);
        Log.Info($"Decoder {codecName} aperto{(d._hwDevice != null ? " con GPU (D3D11VA)" : " in software")}");
        return d;
    }

    /// <summary>
    /// Decodifica un pacchetto. Se esce un fotogramma chiede a <paramref name="acquireTarget"/> dove scriverlo
    /// (puntatore, passo, larghezza, altezza) e lo converte in BGRA. Restituisce true se l'immagine è stata scritta.
    /// </summary>
    public bool Decode(ReadOnlySpan<byte> data, Func<int, int, (IntPtr Ptr, int Stride, int W, int H)> acquireTarget)
    {
        bool wrote = false;
        fixed (byte* p = data)
        {
            _pkt->data = p;
            _pkt->size = data.Length;
            int r = ffmpeg.avcodec_send_packet(_ctx, _pkt);
            _pkt->data = null;
            _pkt->size = 0;
            if (r < 0 && r != ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                Log.Warn("avcodec_send_packet: " + FFmpegLoader.ErrorText(r));
                return false;
            }
        }

        while (true)
        {
            int r = ffmpeg.avcodec_receive_frame(_ctx, _frame);
            if (r == ffmpeg.AVERROR(ffmpeg.EAGAIN) || r == ffmpeg.AVERROR_EOF) break;
            if (r < 0) { Log.Warn("avcodec_receive_frame: " + FFmpegLoader.ErrorText(r)); break; }

            AVFrame* src = _frame;
            bool hw = _frame->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11;
            if (hw)
            {
                // Copia dalla GPU alla memoria (NV12): pochi ms, molto meno della decodifica software.
                ffmpeg.av_frame_unref(_swFrame);
                int t = ffmpeg.av_hwframe_transfer_data(_swFrame, _frame, 0);
                if (t < 0) { Log.Warn("Trasferimento dalla GPU: " + FFmpegLoader.ErrorText(t)); ffmpeg.av_frame_unref(_frame); continue; }
                ffmpeg.av_frame_copy_props(_swFrame, _frame);
                src = _swFrame;
            }
            if (hw != HardwareActive)
            {
                HardwareActive = hw;
                Log.Info(hw ? "Decodifica con la GPU attiva" : "Decodifica in software");
            }

            VideoWidth = _frame->width;
            VideoHeight = _frame->height;
            var (dst, stride, dw, dh) = acquireTarget(VideoWidth, VideoHeight);
            if (dst != IntPtr.Zero && dw > 0 && dh > 0)
            {
                // Il PC codifica sempre in BT.709 "limited": se il flusso non lo dichiara, lo imposto io.
                if (src->colorspace == AVColorSpace.AVCOL_SPC_UNSPECIFIED) src->colorspace = AVColorSpace.AVCOL_SPC_BT709;
                if (src->color_range == AVColorRange.AVCOL_RANGE_UNSPECIFIED) src->color_range = AVColorRange.AVCOL_RANGE_MPEG;
                if (src->color_primaries == AVColorPrimaries.AVCOL_PRI_UNSPECIFIED) src->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
                if (src->color_trc == AVColorTransferCharacteristic.AVCOL_TRC_UNSPECIFIED) src->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
                _lastDstW = dw; _lastDstH = dh;

                _dst->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
                _dst->width = dw;
                _dst->height = dh;
                _dst->color_range = AVColorRange.AVCOL_RANGE_JPEG;
                _dst->colorspace = AVColorSpace.AVCOL_SPC_RGB;
                _dst->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
                _dst->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_IEC61966_2_1;
                _dst->data[0u] = (byte*)dst;
                _dst->linesize[0u] = stride;
                int s = ffmpeg.sws_scale_frame(_sws, _dst, src);
                _dst->data[0u] = null;
                if (s < 0) Log.Warn("sws_scale_frame (decodifica): " + FFmpegLoader.ErrorText(s));
                else wrote = true;
            }
            if (hw) ffmpeg.av_frame_unref(_swFrame);
            ffmpeg.av_frame_unref(_frame);
        }
        return wrote;
    }

    public void Dispose()
    {
        if (_sws != null) { var s = _sws; ffmpeg.sws_free_context(&s); _sws = null; }
        if (_dst != null) { var f = _dst; f->data[0u] = null; ffmpeg.av_frame_free(&f); _dst = null; }
        if (_swFrame != null) { var f = _swFrame; ffmpeg.av_frame_free(&f); _swFrame = null; }
        if (_frame != null) { var f = _frame; ffmpeg.av_frame_free(&f); _frame = null; }
        if (_pkt != null) { var p = _pkt; ffmpeg.av_packet_free(&p); _pkt = null; }
        if (_ctx != null) { var c = _ctx; ffmpeg.avcodec_free_context(&c); _ctx = null; }
        if (_hwDevice != null) { var h = _hwDevice; ffmpeg.av_buffer_unref(&h); _hwDevice = null; }
    }
}
