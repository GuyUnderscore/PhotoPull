# PhotoPull

Copy every photo and video off your iPhone — full-quality originals, straight from the phone, never through iCloud.

- **To a Windows PC** over the USB cable, with the PhotoPull app for Windows.
- **To a USB drive or SSD** plugged straight into the iPhone. No PC needed.

PhotoPull only copies. Nothing on your iPhone is deleted or changed.

## Download

Get both apps from the [latest release](../../releases/latest):

| File | What it is |
|---|---|
| `PhotoPull.ipa` | The iPhone app. Install it with a sideloading tool such as iLoader, SideStore or AltStore. |
| `PhotoPull.exe` | The Windows app. A single file; nothing else to install. |

## Copy to a Windows PC

You need **Apple Devices** (from the Microsoft Store) or **iTunes** installed on the PC. They provide the driver Windows uses to talk to the iPhone over the cable. No sign-in needed.

1. Plug the iPhone into the PC with a USB cable and unlock it. Tap **Trust** if asked.
2. On the iPhone, open PhotoPull, choose **To your PC** and tap **Start**. Allow access to **all photos**.
3. On the PC, open `PhotoPull.exe`, pick a folder under **Save to** and click **Transfer all**.

Keep PhotoPull open on the iPhone until the PC says it's done. The screen stays on by itself.

## Copy to a drive (no PC)

1. Plug a USB drive or SSD into the iPhone.
2. Open PhotoPull, choose **To a drive** and pick a folder on the drive.
3. Keep the app open until it says it's done.

The drive must be formatted **exFAT** (best), **APFS** or FAT32. iPhones can't write to NTFS drives, and FAT32 can't hold files over 4 GB, which long 4K videos often are.

## What gets copied

- Every photo and video in the library, as the original files (HEIC, JPEG, HEVC/MOV, ProRAW…).
- The video half of Live Photos, and the edited version of anything you edited (saved as `NAME_edited.ext`).
- Everything lands in one folder. Files with the same name get a number: `IMG_0001 (1).HEIC`.
- Each file's **Date modified** is set to when the photo or video was taken.

## Stop and resume

Each finished file is recorded in a hidden `.photopull-done.txt` in the destination folder. Stop any time, or unplug; the next run skips everything already copied and cleans up half-written files.

## Things to know

- **Only what's on the phone.** If **Optimize iPhone Storage** is on, some full-size originals live only in iCloud and are skipped. Switch to **Download and Keep Originals** first if you want everything.
- **Keep the iPhone app open.** iOS pauses apps you leave, which pauses the copy. Click **Stop** on the PC first if you need to use the phone.
- **Speed** depends mostly on the cable. A USB 3 (5–10 Gbps) cable is several times faster than the USB 2 cable that comes in the box.
- **Windows SmartScreen** may warn that the app is from an unknown publisher, because it isn't code-signed. Click **More info → Run anyway**.
- **Free Apple accounts** must re-sign sideloaded apps every 7 days. Refresh it in your sideloading tool.

## How it works

The iPhone app listens on a local port (47830) that's only reachable through the USB cable. Apple's Mobile Device service on Windows (installed with Apple Devices or iTunes) tunnels the PC's connection over the cable, and the Windows app asks the phone for its list of files and then for each file. Up to four files copy at once. Nothing goes over Wi-Fi or the internet.

## Building from source

- **iPhone app** (`ios/`): SwiftUI, iOS 17+. The GitHub Actions workflow builds an unsigned `.ipa` on every push to `ios/`. Locally: `brew install xcodegen && cd ios && xcodegen generate`, then build in Xcode.
- **Windows app** (`windows/PhotoPull`): WPF, .NET 10.
  ```
  dotnet publish windows/PhotoPull -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
  ```
  `setup.ps1` installs the built app for all users with a Start menu shortcut.

## License

[MIT](LICENSE)
