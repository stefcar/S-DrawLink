# S-DrawLink

**English** · [Italiano](#italiano)

S-DrawLink turns a Surface (or another Windows tablet with a pen) into a pen display for your Windows PC. The tablet shows one of the PC monitors; pen and fingers control the PC with the lowest possible delay.

- Pen with pressure, tilt, eraser and barrel button, received by Windows as a real pen (Windows Ink)
- Choose which PC monitor to see; the pen always works with its full precision
- Predictive ink: the stroke appears immediately under the pen
- Fingers as native touch or as mouse gestures, with palm rejection
- Toolbar with undo, redo, Ctrl/Shift/Alt and keyboard
- Low-latency H.264/HEVC video over a cable or Wi-Fi, encoded with the graphics card when possible
- Shared clipboard for text and images
- Direct connection between the two devices: no account, no cloud, no data sent to anyone else
- English and Italian, with built-in help (F1)

S-DrawLink is an independent project and is not affiliated with Microsoft. Surface and Windows are trademarks of Microsoft.

![The PC monitor on the Surface](docs/screenshots/en/en-1-disegno.png)

![Pairing on the PC](docs/screenshots/en/en-3-pc.png)

### Download

- Microsoft Store: *S-DrawLink* (contains both apps: **S-DrawLink** for the PC, **S-DrawLink Surface** for the tablet)
- Installers: see the *Releases* page of this repository

Using the tablet as an additional (virtual) monitor is available only in the installer version, because it relies on the third-party [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver).

### Build

Requirements: Windows, .NET 10 SDK, the FFmpeg 8.1 shared libraries (`avcodec-62`, `avutil-60`, `swresample-6`, `swscale-9`) for x64 and/or ARM64, for example the `gpl-shared` builds by [BtbN](https://github.com/BtbN/FFmpeg-Builds/releases). Optional: Inno Setup 6 (installers), Windows SDK `makeappx`/`makepri` (MSIX package).

```
dotnet publish src\SDrawLink.Server\SDrawLink.Server.csproj -c Release -r win-x64 --self-contained false -o out\pc
dotnet publish src\SDrawLink.Client\SDrawLink.Client.csproj -c Release -r win-x64 --self-contained false -o out\surface
```

Use `-r win-arm64` for ARM tablets. Then copy the FFmpeg DLLs next to `S-DrawLink.exe` and `S-DrawLink-Surface.exe`.
`installer\S-DrawLink.iss` builds the installers (its parameters are at the top of the file); `msix\` contains the Store package manifest and images.

### Projects

| Folder | Content |
| --- | --- |
| `src/SDrawLink.Core` | protocol, network discovery, screen capture, video encoding/decoding, pen/touch/key injection |
| `src/SDrawLink.Server` | WPF app for the PC (`S-DrawLink.exe`) |
| `src/SDrawLink.Client` | WPF app for the tablet (`S-DrawLink-Surface.exe`) |
| `src/Shared` | help window and texts (`Guida/*.md`), translations (`Lingue/en.json`, key = Italian text) |

Ports: TCP 47800 (control and video), UDP 47801 (pen and touch), UDP 47802 (finding PCs).

### License

Copyright © Stefano C.

S-DrawLink is free software: you can redistribute it and/or modify it under the terms of the **GNU General Public License v3** (see `LICENSE`).

Third-party components: [FFmpeg](https://ffmpeg.org) with x264 and x265 (GPL-3.0 build, unmodified; sources at [FFmpeg](https://github.com/FFmpeg/FFmpeg) and [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)), FFmpeg.AutoGen (LGPL-3.0), .NET (MIT).

---

## Italiano

S-DrawLink trasforma un Surface (o un altro tablet Windows con penna) in una tavoletta grafica con schermo per il PC Windows. Il tablet mostra un monitor del PC; penna e dita controllano il PC con il minor ritardo possibile.

- Penna con pressione, inclinazione, gomma e pulsante laterale, ricevuta da Windows come una penna vera (Windows Ink)
- Scelta del monitor del PC da vedere, con la penna sempre a piena precisione
- Inchiostro anticipato: il tratto appare subito sotto la penna
- Dita come touch nativo o come gesti del mouse, ignorando il palmo
- Barra con annulla, ripeti, Ctrl/Shift/Alt e tastiera
- Video H.264/HEVC a bassa latenza via cavo o Wi-Fi, codificato dalla scheda video quando possibile
- Appunti condivisi (testo e immagini)
- Collegamento diretto tra i due dispositivi: niente account, niente cloud, nessun dato inviato ad altri
- Italiano e inglese, con guida integrata (F1)

L'uso del tablet come secondo monitor c'è solo nella versione con installer, perché si appoggia a un driver di terzi (Virtual Display Driver).

I requisiti e i comandi per compilare sono nella sezione [Build](#build). L'italiano è scritto nei sorgenti e fa da chiave: nel codice si usa `Tr("testo italiano")`, le finestre XAML le traduce `src/Shared/Traduttore.cs`, l'inglese sta in `src/Shared/Lingue/en.json`. Nei testi della guida, le righe tra `[installer]` o `[store]` e `[fine]` valgono solo per quella versione.

### Differenze della versione per il Microsoft Store

- I dati stanno nella cartella del pacchetto; al primo avvio vengono riprese impostazioni e abbinamenti della versione con installer.
- L'avvio con Windows usa l'attività `SDrawLinkAvvio` del pacchetto, spenta finché non la attiva l'utente.
- Le regole del firewall sono dichiarate nel pacchetto.
- Non c'è il secondo monitor. L'unica capacità limitata è `runFullTrust`.
- La quarta cifra della versione è riservata allo Store: per ogni nuovo invio va aumentata `<Version>` in `Directory.Build.props`.

### Licenza

Copyright © Stefano C. — software libero distribuito con licenza **GNU General Public License v3** (vedi `LICENSE`).
