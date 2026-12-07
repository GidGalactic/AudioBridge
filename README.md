# AudioBridge

AudioBridge is a Windows mixer and soundboard with a phone remote. It can mix a microphone, audio from a selected application, and soundboard clips into a virtual microphone. It also controls compatible Windows media sessions, including YouTube Music.

## Build

Use Windows 11 x64 and the .NET 10 SDK. Run `Build.cmd` or publish from PowerShell:

```powershell
dotnet publish AudioBridge.csproj -c Release -r win-x64 --self-contained true -o publish
```

Open `publish\AudioBridge.exe`. Keep the published files together. The published app bundles the .NET runtime.

## Set up audio

1. Install [VB-CABLE](https://vb-audio.com/Cable/) if you want to send the mix to Discord, a game, or another app as a microphone.
2. In **Audio devices**, select your microphone, **CABLE Input** for the mix output, and your normal headset for monitoring. Click **Apply devices**.
3. In **Mixer**, optionally select the program you want to capture and click **Start engine**.
4. In Discord or the receiving app, select **CABLE Output** as its input. Keep your headset or speakers as the Windows playback device.

The mixer captures one application process tree at a time. If you already hear the selected app normally, leave its **Headphones** toggle off to avoid hearing it twice.

## Soundboard, media, and phone remote

- In **Soundboard**, use **Add sounds** to import local files. Right-click a pad to preview it in headphones or edit its volume, playback mode, or global hotkey.
- **PC media** offers previous, play/pause, next, and seeking when supported by the active Windows media session.
- Start **Phone remote** and scan the QR code from a phone on the same private network. The code expires after five minutes and pairs one phone. Use **Turn off remote** to disconnect it. If Windows asks, allow AudioBridge through the firewall on private networks only. The remote uses local HTTP on TCP port 47835.
- Closing the window hides AudioBridge in the notification area. Use its tray menu to exit.

Settings and imported clips are stored in `%LOCALAPPDATA%\AudioBridge`. This repository contains source code. VB-CABLE is distributed separately by VB-Audio.
