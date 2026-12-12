<p align="center">
  <img alt="Hero image" src="./.github/readme-images/Readme-Hero.png" />
</p>

<p align="center">
  <a style="text-decoration:none" href="https://github.com/ranjan-arnav/BetterSefirah/releases/latest"><img src="https://img.shields.io/github/v/release/ranjan-arnav/BetterSefirah?label=download" alt="Latest release" /></a>
  <a style="text-decoration:none" href="https://github.com/shrimqy/Sefirah"><img src="https://img.shields.io/badge/fork%20of-Sefirah-sefirah?logo=github" alt="Sefirah" /></a>
  <a style="text-decoration:none" href="./LICENSE"><img src="https://img.shields.io/github/license/ranjan-arnav/BetterSefirah" alt="License" /></a>
</p>

**Better Sefirah** links your Android phone to your Windows PC: notifications, messages, calls, photos, clipboard and files, without a Microsoft account. It is a fork of [Sefirah](https://github.com/shrimqy/Sefirah) by [@shrimqy](https://github.com/shrimqy) that keeps working when your phone and PC are not on the same Wi-Fi, over Bluetooth or mobile data, and brings your calls and recent photos to the PC.

The apps are called **Sefirah Local** and install next to the official ones. This repository has the source of both: Windows in [`src`](./src) and Android in [`android`](./android).

- [Features](#features)
- [Installation](#installation)
- [Getting Started](#getting-started)
- [How to Use](#how-to-use)
- [Connections](#connections)
- [Troubleshooting](#troubleshooting)
- [Privacy](#privacy)
- [Building](#building)

## Features

### Added in this fork

- **Works away from home**: When there is no shared Wi-Fi, your devices switch to Bluetooth, or to mobile data through a small relay of your own. No VPN and no open ports.
- **Calls on your PC**: Make, answer, decline, mute and end calls from your PC, and talk through it with Bluetooth calling. Calls you make on the phone show up there too.
- **WhatsApp and other app calls**: See, answer, decline and end calls of apps that show a call notification on Android.
- **Recent Photos**: Browse the latest 20 photos and screenshots of your phone, copy them, or save the original.
- **Image Clipboard everywhere**: Copied images and screenshots go both ways, also over Bluetooth and mobile data.
- **Controls everywhere**: Media controls, volume and the PC's power buttons work on every connection.
- **Faster on Wi-Fi**: Notifications, media and volume arrive at once and in order.

### From Sefirah

- **Clipboard Sharing**: Share clipboard content between your phone and PC, with automatic detection on Android 10+ via Shizuku or desktop ADB.
- **Notifications**: See your phone's notifications on the PC, reply to them and use their buttons.
- **SMS Texting**: Read and send texts from your PC, with dual SIM support.
- **Media Control**: Control your PC's media playback and volume from your phone.
- **File Sharing**: Share files between your devices from the share sheet.
- **Storage Integration**: Browse your phone's storage in File Explorer.
- **Screen Mirroring**: Mirror and control your phone through scrcpy.

## Installation

Both apps need to come from here, as the official ones don't know the features this fork adds. Get the files from the [latest release](https://github.com/ranjan-arnav/BetterSefirah/releases/latest).

### Windows App

Needs Windows 10 (version 2004) or Windows 11 on a 64-bit Intel or AMD PC. Bluetooth calling needs Windows 11.

1. Download `Sefirah-Local.cer` and `Sefirah-Local-x64.msix`.
2. Open the `.cer` file, then select **Install Certificate** → **Local Machine** → **Place all certificates in the following store** → **Trusted People**. Windows only needs this once, because the package is signed with a certificate of its own.
3. Open the `.msix` file and select **Install**.

To update, open the `.msix` of a newer release. Your devices and settings stay.

### Android App

Download and open `Sefirah-Local-android.apk`, and allow your browser or file manager to install apps when Android asks. To update, install the newer `.apk` over it.

The official apps are on the [Microsoft Store](https://apps.microsoft.com/detail/9PJV6D1JPG0H), [Google Play](https://play.google.com/store/apps/details?id=com.castle.sefirah) and [IzzyOnDroid](https://apt.izzysoft.de/fdroid/index/apk/com.castle.sefirah).

## Getting Started

1. Connect your phone and PC to the same network, just this once.
2. Open the app on both. On Android, go through the onboarding page and allow the permissions you need. Android blocks sensitive permissions for apps installed from a file: if notification access is greyed out, open the app's info page, tap **⋮** → **Allow restricted settings**, and try again.
3. Wait for the devices to show up on both, then connect from your phone. **Manual connect** is faster, **Auto connect** tries every address it knows.
4. Accept the request on your PC after checking that the keys match on both devices.
5. Optional: set up [Bluetooth and the relay](#away-from-wi-fi) for when you are away from this network.

**Note:** If the devices find each other but can't connect, allow ports 5149 to 5169 in your firewall.

## How to Use

1. **Clipboard Sharing**:
   - What you copy on your PC goes to your phone when **Clipboard sync** is on in the device settings. For images, also turn on image syncing, and **Add received images to clipboard** on Android.
   - To share automatically **from Android** on Android 10+:
     1. Turn on **Clipboard sync** in the device settings and **Auto-detect clipboard** in the app's Settings.
     2. Grant **Shizuku**, or keep ADB connected from the desktop app. Shizuku is used when it is there, ADB otherwise.
     3. Accessibility is a fallback when neither is available, but it doesn't work everywhere.
   - To share by hand, use the device status notification, the Quick Settings tile or the share sheet.

2. **Calls**:
   - Turn on **Call notifier** in the device settings on Android and allow what it asks for. Without access to the call log, the caller stays unknown.
   - An incoming call shows an alert with **Answer** and **Decline**. A call you answer on the PC or make from your phone opens a window with **Mute** and **End**.
   - To call someone, use the dialer or the call button in the **Calls** tab.
   - Calls in apps like WhatsApp work the same way once the Android app has notification access. Their sound stays on the phone. Use the app's own Windows version to talk on the PC.
   - The **Calls** tab shows your call history, which updates after every call.

3. **Talking on your PC (Bluetooth calling)**:
   - In the **Calls** tab, select **Set up Bluetooth to talk on this PC** and follow the steps, or pair the phone in the Bluetooth settings of Windows. Another app that uses the phone for calls, such as Phone Link, has to let go of it first.
   - Calls you make or answer on the PC then use its speakers and microphone. **Transfer to PC** and **Transfer to phone** move a call between them.
   - Without Bluetooth calling, your phone makes and takes the calls for the PC, and their sound stays on the phone.

4. **Recent Photos**:
   - Turn on **Recent photos** in the device settings on Android, then open the **Photos** tab on your PC.
   - Only small previews are sent at first. A photo is sent when you open it, and the original when you save it.

5. **SMS Texting**:
   - Allow the SMS permissions on Android, then reconnect. Your conversations appear in the **Messages** tab, where you can also switch SIMs.

6. **File Transfer**:
   - Use the share sheet on either device and choose Sefirah. Files need both devices on the same network.

7. **Android Storage**:
   - Needs Android 11 or later. Turn on **Storage access** in the device settings, and your phone's storage appears in File Explorer.
   - This is still experimental, and may not work on older versions of Windows 10 or on modified versions of Windows 11.
   - **WARNING**: DO NOT set the storage location to a folder that already exists, as its contents will be deleted.

8. **Away from Wi-Fi**: <a name="away-from-wi-fi"></a>
   - **Bluetooth**: Pair the phone with your PC, and allow **Nearby devices** in the Android app. Nothing else to set up.
   - **Mobile data**: Set up a [relay](./relay/README.md), for example on a free Cloudflare account, then enter its code in the device settings of both apps. Your devices encrypt the connection between them, so the relay can't read it.
   - **Order**: Bluetooth comes before mobile data. To use mobile data first, change **Connection priority** in the PC's device settings, under **Device addresses**. Wi-Fi always comes first.

9. **Screen Mirroring using [Scrcpy](https://github.com/Genymobile/scrcpy)**:
   - [Download](https://github.com/Genymobile/scrcpy/releases) and extract scrcpy, then set its location in the app's settings, where you can also choose how it starts.
   - The easiest way to start is to connect your phone by USB and click the phone frame. Later, Sefirah connects over the network when the phone's default TCP/IP port is open.
   - For connection problems, see the [scrcpy docs](https://github.com/Genymobile/scrcpy/blob/master/doc/connection.md) and [FAQ](https://github.com/Genymobile/scrcpy/blob/master/FAQ.md). If you like scrcpy, please consider supporting its author [rom1v](https://blog.rom1v.com/about/#support-my-open-source-work).

## Connections

Your devices use the best connection there is, and change over by themselves within a few seconds. Calls, notifications and photos that came in while they were apart are sent when they reconnect.

| | Wi-Fi | Bluetooth | Mobile data relay |
| --- | :---: | :---: | :---: |
| **Priority** | 1 | 2, or 3 if you choose | 3, or 2 if you choose |
| Notifications, SMS, calls, call history | ✅ | ✅ | ✅ |
| Clipboard text and images | ✅ | ✅ | ✅ |
| Recent photos | ✅ | ✅ | ✅ |
| Media, volume and power controls | ✅ | ✅ | ✅ |
| File sharing, Android storage, screen mirroring, MMS attachments | ✅ | ❌ | ❌ |

Networks with a sign-in page, like those of colleges and hotels, usually don't let devices reach each other. Bluetooth and the relay still work there.

## Troubleshooting

- **The devices don't connect on Wi-Fi**: Check that both are on the same network, and that ports 5149 to 5169 are allowed in your firewall.
- **Notifications stop arriving**: Allow Sefirah to run in the background without battery restrictions on your phone. On OnePlus and similar phones, also lock it in the recent apps.
- **Some notifications are missing (Android 15+)**: Android hides sensitive notifications from other apps. Grant the permission with ADB:

  ```sh
  adb shell appops set com.castle.sefirah.local RECEIVE_SENSITIVE_NOTIFICATIONS allow
  ```

  On some phones, including OnePlus, this only works after turning off **system optimization** or **Disable permission monitoring** for apps in **Developer options** → **Apps**. When ADB is connected, the desktop app tries this by itself.
- **Transfer to PC does nothing**: Remove the phone in the Bluetooth settings of Windows, then pair it again with **Set up Bluetooth to talk on this PC** in the **Calls** tab.
- **Calls can't be made or answered from the PC**: Open the PC's device settings on your phone and turn **Call notifier** on again, as an update may need a new permission.
- **Windows won't install the package**: Install `Sefirah-Local.cer` into **Trusted People** of the **Local Machine** first.

## Privacy

Your phone and PC talk to each other directly, encrypted with the keys they exchanged when you paired them. There is no account and no server of ours. The relay, which only you set up, forwards the encrypted connection and can't read it. See the [privacy policy](./.github/Privacy.md) of the original project.

## Linux Status

Sefirah has limited Linux support, and some features are only on Windows. This fork is made and tested for Windows.

## Building

Each script leaves its package in the `artifacts` folder. [`tests/e2e`](./tests/e2e/README.md) runs the desktop app against a simulated phone.

  ```powershell
  .\tools\build-windows.ps1   # needs the .NET 10 SDK
  .\tools\build-android.ps1   # needs a JDK and the Android SDK
  ```

## Screenshots

<p align="center">
  <img alt="Calls, with the call history, the dialer, the phone's notifications and what it plays" src="./.github/readme-images/Screenshot-Calls.png" />
</p>

<p align="center">
  <img alt="Messages, with a conversation open" src="./.github/readme-images/Screenshot-Messages.png" />
</p>

<p align="center">
  <img alt="A recent photo from the phone, ready to copy or save" src="./.github/readme-images/Screenshot-Photos.png" />
</p>

<p align="center">
  <img alt="The call window" src="./.github/readme-images/Screenshot-Call.png" width="360" />
</p>

<p align="center"><sub>The people, messages and photos are made up. <a href="./tests/e2e/screenshots.py"><code>tests/e2e/screenshots.py</code></a> makes these pictures.</sub></p>

## Support

Please don't report problems with this fork to the original project. If the official app has the same problem, its [issues](https://github.com/shrimqy/Sefirah/issues) and [Discord server](https://discord.gg/MuvMqv4MES) are the right place.

## Thanks

Everything here builds on [Sefirah](https://github.com/shrimqy/Sefirah) and [Sefirah-Android](https://github.com/shrimqy/Sefirah-Android) by [@shrimqy](https://github.com/shrimqy). If you like it, please consider supporting the original project.

I would also like to express my thanks to [@PrimalZed](https://github.com/PrimalZed) for his work on [CloudSync](https://github.com/PrimalZed/CloudSync) and to [@rom1v](https://github.com/rom1v) for developing [Scrcpy](https://github.com/Genymobile/scrcpy). Without them Android storage and Screen mirroring features wouldn't be possible.
