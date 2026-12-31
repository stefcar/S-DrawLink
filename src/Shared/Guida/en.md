# S-DrawLink Help

## What S-DrawLink is
S-DrawLink turns a Surface (or another Windows tablet with a pen) into a **pen display** for your PC. The Surface shows one of the PC monitors; whatever you do with the pen and your fingers reaches the PC with the lowest possible delay.
- The pen works like on a real graphics tablet: **pressure**, **tilt**, **eraser** and **barrel button**.
[installer]
- You can choose which PC monitor to see, or use the Surface as a **second monitor**.
[fine]
[store]
- You can choose which PC monitor to see.
[fine]
- The devices connect over a **cable** or the same **Wi-Fi** network.

## What you need
- A PC with Windows 10 (version 1809 or later) or Windows 11.
- A Surface or a Windows tablet with a pen.
- S-DrawLink installed on **both**: on the PC you use the **S-DrawLink** app, on the Surface the **S-DrawLink Surface** app.
- The PC and the Surface connected with a network cable or to the same Wi-Fi network.
> From the Microsoft Store both apps are installed together: on the PC open "S-DrawLink", on the Surface "S-DrawLink Surface".

## First connection
1. On the PC start **S-DrawLink**. It keeps running in the notification area, next to the clock.
2. On the Surface start **S-DrawLink Surface**: after a few seconds the PC shows up in the list.
3. Choose the PC and tap **Connect**.
4. The first time, the PC shows a **6-digit code**: enter it on the Surface and tap **Confirm**. From then on the connection is direct.
> If the PC does not show up, tap **Enter an address manually** and type the IP address shown on the PC under **About › This PC**.

## Cable or network
The delay depends mostly on the connection:
- **Two USB-C → Ethernet adapters with a network cable**: about 1 ms. This is the most stable option and needs no configuration.
- **Thunderbolt 4 / USB4 cable**, if both the PC and the Surface support it: about 1 ms.
- **5 or 6 GHz Wi-Fi with the PC wired to the router**: 3–10 ms.
- **PC and Surface both on Wi-Fi**: 5–20 ms, with occasional spikes.
A plain USB-C cable between the PC and the Surface does **not** create a network: you need the Ethernet adapters or a Thunderbolt/USB4 cable. In the list of PCs, S-DrawLink shows the connection type and recommends the cable when available.

## The Surface toolbar
On the side of the screen there is a toolbar with the most used commands:
- **Pen only / Pen + fingers**: chooses whether your fingers act on the PC.
- **Undo** and **Redo**: send Ctrl+Z and Ctrl+Y to the program in the foreground.
- **Ctrl, Shift, Alt**: stay pressed until you tap them again (for example Shift to draw straight lines).
- **Keyboard**: opens the Surface keyboard; the keys reach the PC. The Type Cover works too.
[installer]
- **Monitor**: chooses the PC monitor or turns on the second monitor.
[fine]
[store]
- **Monitor**: chooses the PC monitor.
[fine]
- **Settings**: toolbar, fingers, predictive ink, status bar, toolbar side, language, help.
- **Disconnect**: ends the session.
In **Settings › Toolbar** you can keep it **always visible**, **hidden** or **automatic**: in automatic mode, after a few seconds only a small tab is left, and the toolbar comes back when you bring the pen close to the edge or tap the tab.

## Pen and fingers
### Pen only
Fingers do nothing on the PC: you can rest your hand on the screen while you draw.
### Pen + fingers
The pen writes and clicks, fingers tap, zoom and pan. Your palm is ignored: when the pen is close to the screen, when the contact area is too large, and when the Surface recognizes it as a palm.
### How fingers reach the PC
In **Settings › Fingers** choose between:
- **Native touch**: the program on the PC receives real fingers (zoom and rotate in Photoshop, Krita, OneNote…).
- **Mouse gestures**, for programs that ignore touch: tap = click, press and hold = right-click, one or two fingers = scroll, pinch = zoom.
### Pen settings on the PC
On the **Pen and touch** page of the PC you can turn pressure, tilt, hover cursor and palm rejection on or off, and adjust the **pressure curve** (soft or firm).
> Some programs read the pen only through Wintab, the old Wacom driver. To get pressure, choose **Windows Ink** in their preferences.

## Writing without delay
- **Predictive ink**: the Surface immediately draws a thin line under the pen, which disappears as soon as the PC image contains the real stroke. Turn it on or off in **Settings › Predictive ink**.
- The **status bar** at the top shows the real **pen → screen** delay, the frames per second and the video encoding.
- On the PC, on the **Screen** page, **Priority** chooses between **lowest latency** and **maximum sharpness**. **Automatic** starts with sharpness and switches to latency if the Surface cannot keep up.
- If the image stutters, lower the frames per second or the maximum bandwidth, or use the cable.

[installer]
## Monitors and second monitor
[fine]
[store]
## Monitors
[fine]
### Choosing the monitor
Tap **Monitor** on the Surface toolbar, or click a monitor on the **Connection** page of the PC. The pen always works with the full precision of that monitor.
[installer]
### The Surface as a second monitor
S-DrawLink can add a monitor with the Surface resolution to Windows, so you extend the desktop instead of mirroring it. This needs the **Virtual Display Driver**, free and open source:
1. On the PC open **About › Surface as a second monitor** and press **Install the driver**. Confirm the Windows prompts; if the "Virtual Driver Control" program appears, press **Install Driver**.
2. Press **Check again**: the driver must show as installed.
3. On the Surface tap **Monitor › Use the Surface as a second monitor**. The first time, Windows asks for administrator confirmation **only once**.
4. Drag windows onto the new monitor as you would with a real one.
When the Surface disconnects, the virtual monitor is turned off (this can be disabled). The scale of the new monitor is set in Windows, under **Settings › Display**.
[fine]

## Shared clipboard
Copy on the PC and paste on the Surface, and vice versa: text and images up to 16 MB. Turn it off on the PC under **About › Shared clipboard**.

## Settings on the PC
- **Connection**: connection status, pairing code, pen and video delay, shared monitor.
- **Screen**: video encoder, color (4:4:4 or 4:2:0), priority, frames per second, video resolution, maximum bandwidth. Changes apply immediately.
- **Pen and touch**: pressure, tilt, hover cursor, palm rejection, pressure curve.
- **Shortcuts**: what the Surface toolbar commands do.
[installer]
- **About**: version, language, startup, clipboard, second monitor, network addresses, tools.
[fine]
[store]
- **About**: version, language, startup, clipboard, network addresses, tools.
[fine]

## Startup and notification area
- S-DrawLink on the PC can start by itself when you sign in to Windows, in the background: turn it on under **About › Startup**.
- When you close the window it keeps running in the notification area, next to the clock. Click the icon to open it again, right-click › **Exit S-DrawLink** to quit.
- In the Microsoft Store version, automatic start can also be managed in **Windows Settings › Apps › Startup**.

## Language
S-DrawLink is available in Italian and English. **Automatic** uses the language chosen during installation or the Windows language.
- On the PC: **About › Language**.
- On the Surface: **Settings › Language** on the toolbar, or the **Language** link on the connection screen.

## Known limitations
[installer]
- To control programs started **as administrator**, also start S-DrawLink on the PC as administrator: this is a Windows security rule.
[fine]
[store]
- Programs started **as administrator** cannot be controlled from the Surface: this is a Windows security rule.
[fine]
- The lock screen and Windows confirmation prompts (UAC) are not shown on the Surface.
- On monitors rotated to portrait, the image on the Surface is not rotated.

## Troubleshooting
### The Surface cannot find the PC
- Check that S-DrawLink is open on the PC (icon next to the clock).
- Check that the PC and the Surface are on the same network or connected by cable.
[installer]
- On the PC open **About › Allow in firewall**.
[fine]
[store]
- The firewall rule is already included. If Windows shows a firewall prompt, allow access.
[fine]
- Try **Enter an address manually** with the address shown on the PC under **About › This PC**.
### The image stutters or lags
Use the cable, or lower frames per second and maximum bandwidth on the **Screen** page of the PC. On Wi-Fi, prefer the 5 or 6 GHz network.
### The image is not sharp
On the **Screen** page of the PC choose **Maximum sharpness** and color **Automatic (4:4:4 when possible)**. Check what the **Encoding** item shows on the **Connection** page.
### The pen has no pressure in a program
In the program's preferences choose **Windows Ink** instead of Wintab, and check that pressure is on in the **Pen and touch** page of the PC.
### Different versions
The PC and the Surface must have the same version of S-DrawLink: update both.
### Log files
On the PC: **About › Open log folder**. Attach the logs when you report a problem.

## Privacy and information
- S-DrawLink only connects your PC and your Surface: image, pen and clipboard travel directly between the two devices, on your network. No data is sent to anyone else.
- The pairing code prevents other devices from connecting to your PC without permission.
- Ports used: TCP 47800 (control and video), UDP 47801 (pen and touch), UDP 47802 (finding PCs).
- S-DrawLink is free software under the GNU GPL 3 license: the source code is on github.com/stefcar/S-DrawLink.
- Video uses the FFmpeg libraries (ffmpeg.org); the license is in the FFmpeg-LICENSE.txt file in the program folder.
- © Stefano C. — Contact: esc.softsolutions@gmail.com
