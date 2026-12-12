<p align="center">
  <img alt="Hero image" src="./.github/readme-images/Readme-Hero.png" />
</p>

<p align="center">
  <a style="text-decoration:none" href="https://github.com/ranjan-arnav/BetterSefirah/releases/latest"><img src="https://img.shields.io/github/v/release/ranjan-arnav/BetterSefirah?label=download" alt="Latest release" /></a>
  <a style="text-decoration:none" href="https://github.com/shrimqy/Sefirah"><img src="https://img.shields.io/badge/fork%20of-Sefirah-sefirah?logo=github" alt="Sefirah" /></a>
  <a style="text-decoration:none" href="./LICENSE"><img src="https://img.shields.io/github/license/ranjan-arnav/BetterSefirah" alt="License" /></a>
</p>


**Better Sefirah** is a fork of [Sefirah](https://github.com/shrimqy/Sefirah) by [@shrimqy](https://github.com/shrimqy), which enables seamless clipboard and notification sharing between your Windows PC and Android device. This fork keeps the two connected when they are not on the same Wi-Fi, over Bluetooth or mobile data, and brings your phone's calls and recent photos to your PC.

The apps are called **Sefirah Local** and install next to the official ones. This repository has the source of both: Windows in [`src`](./src) and Android in [`android`](./android).

## Features

### Added in this fork

- **Works away from home**: When the Wi-Fi connection is gone, your devices switch to Bluetooth, or to mobile data through a small relay of your own. No VPN and no open ports.
- **Calls on your PC**: Make, answer, decline, mute and end your phone's calls from your PC. Calls you make from the phone show up there too.
- **WhatsApp and other app calls**: The same for calls in apps that show a call notification on Android.
- **Recent Photos**: Browse the latest 20 photos and screenshots of your phone, copy them, or save the original.
- **Image Clipboard everywhere**: Copied images and screenshots go in both directions, also over Bluetooth and mobile data.
- **Controls everywhere**: Media controls, volume and the PC's power buttons work on every connection.
- **Faster on Wi-Fi**: Notifications, media and volume no longer wait for the network, and arrive in order.

### From Sefirah

- **Clipboard Sharing**: Seamlessly share clipboard content between your Android device and Windows PC, with automatic detection on Android 10+ via Shizuku or desktop ADB.
- **Media Control**: Control media playback and volume of your PC from android.
- **File Sharing**: Share files between your devices easily.
- **Storage Integration**: Integrate your Android storage into the Windows Explorer.
- **Notification**: Allows toasting the notifications from your android in desktop.
- **Screen mirroring**: Mirror and control the Android device via scrcpy.
- **SMS Texting**: Send and receive SMS texts from your Android device to your Windows PC.
- **Phone Call**: View and answer phone calls from your Android device on your Windows PC.

## Connections

Your devices use the best connection there is, and change over by themselves within a few seconds:

| | Wi-Fi | Bluetooth | Mobile data relay |
| --- | :---: | :---: | :---: |
| **Priority** | 1 | 2 | 3 |
| Notifications, SMS, calls | ✅ | ✅ | ✅ |
| Clipboard text and images | ✅ | ✅ | ✅ |
| Recent photos | ✅ | ✅ | ✅ |
| Media, volume and power controls | ✅ | ✅ | ✅ |
| File sharing, Android storage, screen mirroring, MMS attachments | ✅ | ❌ | ❌ |

## Linux Status

Support for linux is limited. Some features may not available on Linux that are on Windows.

## Limitations

### **Notification Sync**
- Due to Android's restrictions, sensitive notifications are no longer visible from Android 15 onwards.
- To work around this limitation, grant the necessary permission using ADB:

  ```sh
  adb shell appops set com.castle.sefirah.local RECEIVE_SENSITIVE_NOTIFICATIONS allow
  ```

- On some devices (e.g. OnePlus), this may fail until you disable **system optimization** or **Disable permission monitoring** for apps in **Developer options** → **Apps**. After that, run the command again.
- If ADB is connected, the desktop app will attempt to grant this permission automatically when the device comes online.

### **Calls**
- The audio of a call stays on your phone, unless Bluetooth calling works on your PC. That part is up to Windows. If **Transfer to PC** does nothing, remove the phone in the Bluetooth settings of Windows and pair it again from Sefirah.
- The sound of calls in apps like WhatsApp always stays on the phone. Use the app's own Windows version to talk on the PC.
- App calls are recognized by their notification, so the app needs notification access, and an app that shows no call notification can't be supported.

## Installation

Both apps need to come from here. The official app doesn't know the features this fork adds. Get the files from the [latest release](https://github.com/ranjan-arnav/BetterSefirah/releases/latest).

### Windows App

Needs a 64-bit Intel or AMD PC. The package is signed with a certificate of its own, which Windows has to trust once:

1. Download `Sefirah-Local.cer` and `Sefirah-Local-x64.msix`.
2. Open the `.cer` file, then select **Install Certificate** → **Local Machine** → **Place all certificates in the following store** → **Trusted People**.
3. Open the `.msix` file and select **Install**.

### Android App

Download and open `Sefirah-Local-android.apk`, and allow your browser or file manager to install apps when Android asks.

The official apps are on the [Microsoft Store](https://apps.microsoft.com/detail/9PJV6D1JPG0H), [Google Play](https://play.google.com/store/apps/details?id=com.castle.sefirah) and [IzzyOnDroid](https://apt.izzysoft.de/fdroid/index/apk/com.castle.sefirah).

## How to Use

1. **Setting Up**:
   - On the Android device, allow the necessary permissions on the onboarding page. (**Note:** Allow restricted settings from App Info after attempting to grant notification access or accessibility permission, as Android blocks side-loaded apps from requesting sensitive permissions.) For automatic clipboard sync on Android 10+, also grant **Shizuku** if you use it, or keep ADB connected from the desktop app.
   - Ensure both your Android device and Windows PC are connected to the same network.
   - Launch the app on your Windows PC and wait for the devices to show up on both.
   - Initiate the connection on your Android device using either manual connect or auto connect. Manual connect is faster, while auto connect takes a bit more time to determine which IP address works for you.
   - Once the connection is initiated, Windows will receive a pop-up to accept or decline the connection. Ensure that the keys match on both devices.
   - After the authentication is done, you should be navigated to the home screens on both devices, wait a bit for the notifications on Windows to load up for the first time.

    **Note:** If the devices can't connect even though both discover each other, make sure to check your firewall settings and these ports are open; 5149 to 5169. 

2. **Clipboard Sharing**:
   - When you copy content on your desktop, it will automatically sync with your Android device (provided you have enabled this feature in the device settings). If you have also enabled image syncing, images should be sent as well. **Note:** You must enable the 'Add received images to clipboard' option for received images to be placed on the Android clipboard.
   - To automatically share the clipboard **from Android to desktop** on Android 10+:
     1. Enable **Clipboard sync** preference in the device settings.
     2. Enable **Auto-detect clipboard** in the app Settings page.
     3. Prefer granting **Shizuku** access, or keep the device connected over **ADB** from the desktop app. The app prefers Shizuku when available and falls back to ADB.
     4. Accessibility remains a fallback when Shizuku/ADB are unavailable and you have granted accessibility permission, but it may not work in every scenario.
   - To manually share the clipboard, use the persistent device status notification, the Quick Settings tile, or the share sheet.
3. **File Transfer**:
   - Use the share sheet on your Android or Windows device and select the app to share files between the devices.
4. **Android Storage**:
   - You would need Android 11 or higher
   - Enable storage access permission in Android app's settings and the desktop app will create a link to the Android storage in the File Explorer.
   - **Note:** This feature is still a bit experimental and may not work on all Windows versions especially older versions of Windows 10 and other unofficial debloated Windows 11 versions.
   - **WARNING**: DO NOT set the remote storage location to a pre-existing folder as it will delete the contents of that folder.
5. **SMS Texting**:
    - Grant all the permissions required from the permissions page in Android. After that, reconnect and the messages should appear in the Messages tab in the Desktop app. You can now view and send texts as sms. You can also switch sims if your device has dual sims. Attachments have not been implemented yet.

6. **Calls**:
    - Enable **Call notifier** in the device settings on Android, and allow the permissions it asks for. Without access to the call log, the caller stays unknown.
    - An incoming call shows an alert with **Answer** and **Decline**. An answered call, or one you make from the phone, opens a window with **Mute** and **End**.
    - To call someone from your PC, use the dialer or the call button in the **Calls** tab. Your phone makes the call and keeps the audio, unless Bluetooth calling works on your PC.
    - Calls in apps like WhatsApp work the same way, once the Android app has notification access.

7. **Bluetooth calling**:
    - Remove your Bluetooth device if you have already registered with another app
    - Pair your Bluetooth device to PC either through the in-app Bluetooth pairing or through the Windows settings.

8. **Recent Photos**:
    - Enable **Recent photos** in the device settings on Android, then open the **Photos** tab in the Desktop app.
    - Only small thumbnails are sent at first. A photo is sent when you open it, and the original when you save it.

9. **Away from Wi-Fi**:
    - **Bluetooth**: Pair the phone and the PC in the Bluetooth settings of Windows, and allow **Nearby devices** in the Android app. There is nothing else to set up.
    - **Mobile data**: Set up a [relay](./relay/README.md), for example on a free Cloudflare account, then enter its code in the device settings of both apps. The connection is encrypted between your devices, so the relay can't read it.
    
10. **Screen Mirroring using [Scrcpy](https://github.com/Genymobile/scrcpy)**:
   - You would need to [download](https://github.com/Genymobile/scrcpy/releases), extract and set the scrcpy location in App settings.
   - You can specify your preferences for the scrcpy to launch with in the screen mirroring section.
   - For initiating screen mirroring, the easiest way would be to plug your device through usb and start it by clicking on Phone frame.
   - Sefirah will try to connect to your device if the default tcpip port is open for subsequent connections.
   - If you have any doubts or problems in connecting scrcpy, refer [scrcpy docs](https://github.com/Genymobile/scrcpy/blob/master/doc/connection.md) and [Scrcpy FAQ](https://github.com/Genymobile/scrcpy/blob/master/FAQ.md).
   - If you like their project, please consider supporting the author [rom1v](https://blog.rom1v.com/about/#support-my-open-source-work)

## Building

Each script leaves its package in the `artifacts` folder. [`tests/e2e`](./tests/e2e/README.md) runs the desktop app against a simulated phone.

  ```powershell
  .\tools\build-windows.ps1   # needs the .NET 10 SDK
  .\tools\build-android.ps1   # needs a JDK and the Android SDK
  ```

## Screenshots

<p align="center">
  <img alt="Screenshots" src="./.github/readme-images/Screenshot.png" />
</p>

## Support

Please don't report problems with this fork to the original project. If the official app has the same problem, its [issues](https://github.com/shrimqy/Sefirah/issues) and [Discord server](https://discord.gg/MuvMqv4MES) are the right place.

## Thanks

Everything here builds on [Sefirah](https://github.com/shrimqy/Sefirah) and [Sefirah-Android](https://github.com/shrimqy/Sefirah-Android) by [@shrimqy](https://github.com/shrimqy). If you like it, please consider supporting the original project.

I would also like to express my thanks to [@PrimalZed](https://github.com/PrimalZed) for his work on [CloudSync](https://github.com/PrimalZed/CloudSync) and
 to [@rom1v](https://github.com/rom1v) for developing [Scrcpy](https://github.com/Genymobile/scrcpy). Without them Android storage and Screen mirroring features wouldn't be possible.
