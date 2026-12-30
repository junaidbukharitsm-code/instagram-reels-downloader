# Instagram Reels Downloader (Reel Saver)

A small Windows app that downloads the reels of an Instagram page in bulk. Paste a page link, choose how many you want at a time, and each video is saved with its caption as the file name.

**It is one `.exe` with nothing to install.** No Python, no command line, no API key, and no third-party download site in between.

![Reel Saver downloading a page, shown with sample data](docs/screenshot.png)

## Download

**[Download ReelSaver.zip](../../releases/latest)** for 64-bit Windows 10 and 11, extract it, and open `ReelSaver.exe`.

If Windows shows "Windows protected your PC", choose **More info**, then **Run anyway**. The app is not code-signed. You can also [build it yourself](#build-it-yourself) in one step.

## Features

- **Bulk download in batches:** get the first 50 reels, then the next 50, and so on. You choose the batch size.
- **Captions as file names:** `5 minute breakfast ideas.mp4` instead of a random code. Emoji and non-Latin scripts such as Urdu work too.
- **Picks up where it left off:** it remembers which reels are done, even if you close the app or move the videos.
- **Recovers by itself:** it retries after a lost connection, a page reload or an expired video link, and gives failed reels a second try.
- **Respects slow-down requests:** if Instagram asks it to slow down, it shows a countdown, waits, then goes on.
- **Explains problems:** **Copy report** copies the activity log, without passwords or cookies.

## How to use it

1. Sign in to Instagram on the right side of the window. This is needed only the first time.
2. Paste a page link, such as `https://www.instagram.com/pagename/`.
3. Set **How many at a time** and press **Download first 50**.
4. Press **Download next 50** to go on.

The videos are saved in `Downloads\pagename\`.

## Questions

**Why do I have to sign in?**
Instagram shows only a few reels to visitors who are not signed in. You sign in on Instagram's own page, and the app does not read your password.

**It stopped or shows a countdown. Is it broken?**
Usually not. Instagram limits how fast an account can load reels. Leave the app open and it continues when the countdown ends. If it does stop, everything saved so far is kept, and the same button continues from there.

**Can it download private pages?**
Only if the account you signed in with already follows them.

**What happens to long captions?**
Windows limits the length of file names, so captions are cut at about 150 characters. Characters that Windows does not allow are replaced.

**It says WebView2 is missing.**
Install Microsoft's free [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/). Windows 11 includes it, and most Windows 10 computers already have it.

## Build it yourself

Download the source and run `build.bat`. It uses the C# compiler that comes with Windows, so Visual Studio is not needed.

## How it works

```mermaid
flowchart LR
    A[Page link] --> B[Open the reels tab in an embedded browser]
    B --> C[Scroll until enough new reels are listed]
    C --> D[Get each reel's video address and caption]
    D --> E[Download and name the video]
    E --> F[Remember it as done]
```

The app is written in C# with Windows Forms and Microsoft WebView2.

| File | Purpose |
| --- | --- |
| `src/Program.cs` | Startup; unpacks the bundled WebView2 parts |
| `src/MainForm.cs` | The window |
| `src/WebBrowserPane.cs` | The embedded Instagram browser |
| `src/Engine.cs` | Lists reels, downloads them, handles retries and pauses |
| `src/Scripts.cs` | Scripts that run inside the Instagram page |
| `src/Names.cs` | Turns captions into valid file names |
| `src/History.cs` | Remembers which reels are done |
| `src/LogFile.cs` | The log behind "Copy report" |

## Privacy

There is no server and no tracking. The sign-in, history and log stay on your computer, in `%LOCALAPPDATA%\ReelSaver`.

## Please use it responsibly

- Download your own reels, or ones you have permission to use. The videos belong to the people who made them.
- Instagram's terms do not allow automated collection without its permission, and it can restrict accounts for it. The app pauses 2 to 4 seconds between reels, but the risk stays with the account you use.
- Instagram changes its site from time to time, which can stop the app from working until it is updated. If that happens, please [open an issue](../../issues) and paste the report.

This project is not affiliated with or endorsed by Instagram or Meta.

## License

[MIT](LICENSE). The bundled WebView2 files are Microsoft's; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

⭐ If this helps you, a star is appreciated!
