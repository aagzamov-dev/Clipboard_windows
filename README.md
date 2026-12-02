# Clipboard for Windows 11

A compact native clipboard manager in C# / .NET 10 and WPF. This is an independent Git repository; the macOS app remains in the sibling `../MacOS` repository.

## Download

- [Windows 11 x64 installer](https://github.com/aagzamov-dev/Clipboard_windows/releases/latest/download/Clipboard-Windows-x64-Setup.exe) for most Intel and AMD PCs
- [Windows 11 ARM64 installer](https://github.com/aagzamov-dev/Clipboard_windows/releases/latest/download/Clipboard-Windows-arm64-Setup.exe) for Windows on Arm
- [Release page](https://github.com/aagzamov-dev/Clipboard_windows/releases/latest) for ZIPs and SHA-256 checksums

Run Setup, then open Clipboard from Start. Setup installs for your Windows account and includes the .NET runtime. The installer is unsigned, so Windows may show a publisher warning.

Quit Clipboard from its tray menu before upgrading or uninstalling. To switch from an older installation made by `Install.ps1`, first run its installed `Uninstall.ps1`. If you used **Launch at login**, turn it off and save, then turn it back on and save to register the new copy. Setup-based installs can be upgraded by running a newer Setup or removed from **Settings → Apps → Installed apps**. History and preferences stay in `%LOCALAPPDATA%\Clipboard`.

## Use

Open Clipboard from Start or run `Clipboard.exe` from a complete extracted Windows ZIP. Choose **Start local history** to begin recording; existing clipboard contents are not captured. History stays on your PC in `%LOCALAPPDATA%\Clipboard`.

Press **Ctrl+Alt+V** or click the tray icon to open beside the mouse, on the mouse’s monitor. The popup respects taskbars, negative monitor coordinates, and mixed DPI. Its list size is remembered per monitor. Opening uses a 65 ms fade when system animations are enabled; dismissal is immediate.

In **Settings → General**, enable **Use Windows+V** to open Clipboard instead of the Windows clipboard popup while this app is running. The switch applies and saves immediately, releasing the custom main shortcut; Cancel does not undo it. The custom shortcut editor is disabled until you turn the option off; its previous combination is remembered. Other settings still require Save, including imported or reset settings. Windows settings and clipboard history are untouched, and normal Windows+V handling returns when the option is off or Clipboard quits. You can also enable a separate custom shortcut for **pinned entries** (initially Ctrl+Alt+Shift+V). It opens all pins without old search, type, or date restrictions; the normal shortcut or tray exits pinned mode and returns to the configured default date range. Both options are off by default, and a conflict or failed save keeps the previous shortcuts.

- Click an entry to paste into the previous app. Right-click an entry to copy it and close Clipboard, ready for manual paste. Its **Preview** button opens the editor; **Copy** copies without pasting or closing. Hover the icons for names and shortcuts.
- Turn on **Keep open** in the header to keep Clipboard above other apps while you work or paste. Turn it off to restore automatic dismissal; closing the picker resets the mode. Opening Settings or Clear history closes the picker and resets the mode too. Returning to the kept-open picker uses the previous app identified by Windows as its paste destination; an unavailable or invalid destination clears the target. Each row has its own **Pin/Unpin** button; highlighted pins indicate saved pinned entries and do not trigger paste.
- The compact picker defaults to 380 × 420 DIP. Drag the title area to move it or an edge to resize. Existing per-monitor list sizes are kept. Select a row, hover over it, or focus it with the keyboard to reveal its Pin, Preview, and Copy buttons. Image entries show thumbnails and a larger preview. Local PNG, JPEG, BMP, GIF, TIFF, and ICO file references can also be previewed without changing file Copy/Paste behavior. Image files on shares, redirected/linked paths, and unsupported locations stay as references. Previews are limited to 20 MB and 64 million source pixels. Thumbnails decode to a 160-pixel edge and larger previews to 1024 pixels. Hidden or recycled rows cancel their pending previews.
- Preview opens beside the list at the same width and height when there is enough space. The editor starts at the top left. Opening or closing Preview keeps the window position. Near an edge the preview can use the available space or switch to a single pane. Use the Preview header’s **×** to return to the list. The saved list size is used each time Preview opens.
- The filter row shows Search, date, type, previous and next day, and Pinned. Click the search icon or press **Ctrl+F** to replace the row with a search field. The **×** in the field clears the query and restores the filter controls. Every ordinary opening returns to the configured default date range (**Today** by default under **Settings → History**). The pinned shortcut shows pins from all dates. History loads in pages of 100 with virtualized rows. A compact footer keeps paging controls together and shows **Back to top** after scrolling down.
- Edit text in Preview. **Save** updates history; Copy/Paste use the draft immediately. Text actions trim whitespace, remove blank lines, and change case.
- Ctrl-click or Shift-click text entries to select several. Space opens their combined editable preview. Original entries stay unchanged; combined drafts are retained per selection until copied/reverted/discarded.
- New captures wait behind **Refresh** while you browse or edit. New copies never overwrite your active draft or selection.
- History has no item limit. Automatic deletion is off by default, including for legacy settings imports. In **Settings → History**, optionally enable deletion after **1, 7, 30, or 60 days**. Saving this option permanently removes eligible old copies immediately, then daily while the app runs; pins, unsaved drafts, and the newest copy are kept. **Clear history** remains in Settings for manual cleanup of copies older than 7, 30, or 90 days, all unpinned history, or everything. Manual cleanup requires confirmation and uses the same age protections.
- The tray menu pauses recording manually or for 5, 15, or 60 minutes. Recording also suspends while Windows is locked.
- Settings includes System/Light/Dark appearance, app exclusions, launch at login, backup/restore, and settings import/export.
- Windows 11 acrylic, rounded corners, and native window shadows frame the popup and settings. Transparency follows Windows accessibility and transparency preferences; unsupported systems use a solid background.

## Shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+Alt+V | Toggle popup; configurable in Settings |
| Ctrl+, | Settings |
| Ctrl+F | Search |
| Down in search | Move to history list |
| Up/Down, Shift+Up/Down | Navigate / extend selection |
| Ctrl+Left / Ctrl+Right | Browse backward / forward by one day, up to Today |
| Ctrl+Down / Ctrl+Up | Browse one screen of history and select its first row. A clipped bottom row starts the next screen. |
| Space in list | Toggle preview |
| Enter | Paste selected entries |
| Ctrl+Enter | Paste current selection/draft from the editor |
| Shift+Enter / Ctrl+Shift+Enter | Paste plain text from list / editor |
| Ctrl+C / Ctrl+Shift+C | Copy selection / current draft |
| Ctrl+S | Save individual text draft |
| Ctrl+P | Pin/unpin list selection |
| Ctrl+1–Ctrl+9 | Paste a corresponding result from the current page |
| Delete | Delete list selection; Undo restores it before cleanup |
| Escape | Close focused search, clear bulk selection, close preview, or dismiss |

Text fields retain normal editing shortcuts. Unsaved drafts stay in memory across popup dismissal; normal Quit asks to save or discard. As with ordinary unsaved documents, a crash, forced termination, or OS shutdown can lose unsaved drafts.

## Privacy and limits

No accounts, analytics, clipboard uploads, or background network traffic are included unless update checks have been configured for a Windows release repository. The local SQLite database is **not encrypted**; use the app only for content you intend to keep. Supported confidential markers (including Windows history exclusion and common password-manager markers) are skipped; this is not secret detection. App exclusions check both clipboard owner and foreground executable names.

Text/RTF: 2 MB each. PNG images: 20 MB and 64 million pixels. File references: 100 per copy. Total edited draft text: 8 MB. Image previews decode to at most a 1024-pixel edge. Busy clipboard reads retry briefly on a dedicated STA thread; capture has a bounded queue, and a skipped/failed capture is reported.

Automatic paste first copies the selected item and verifies the private marker using a single native clipboard snapshot. It then restores the remembered destination, waits for released modifier keys and checks that Windows still has the verified data before sending Ctrl+V once. If Windows blocks activation or keyboard input, the verified copy remains available for manual paste while it is still current. If the clipboard changes, Clipboard asks you to copy the item again. The app never elevates itself to bypass Windows restrictions.

Clipboard write failures list the operation and verification stage under **Settings → Problems**, with Windows error codes when available. These entries omit clipboard contents and the private write marker.

Backups are either plain ZIP databases or password-encrypted, streaming AES-256-GCM archives with PBKDF2-SHA256 (310,000 iterations). Deleted entries are scrubbed from exported snapshots. Restore validates schema, limits, identities and content hashes, then merges in one transaction; conflicts or authentication failures leave live history intact. File backups include references, not original files. Backups are limited to 200,000 active entries and a 2 GB database/archive. Backups are Windows-specific and do not import the Mac archive format.

## Build, check, package

Install the **.NET 10 SDK** and **PowerShell 7** (`pwsh`). From this folder:

```powershell
./Scripts/check.ps1
# Run from source on Windows:
dotnet run --project src/Clipboard.Windows
# Create a self-contained x64 ZIP:
./Scripts/publish.ps1 -Runtime win-x64
# Or ARM64:
./Scripts/publish.ps1 -Runtime win-arm64
```

On Windows, `check.ps1` also runs isolated WPF image-preview component checks. They use temporary sample history and hidden composition targets, never the live clipboard or visible app windows. Optional layout renders: `dotnet run --project tests/Clipboard.Windows.Tests -c Release -- --render .build/image-review`.

To exercise clipboard writes on Windows, run `dotnet run --project tests/Clipboard.Windows.Tests -c Release -- --isolated-clipboard`. This test uses synthetic entries and requires permission to create a private window station. It exits before touching the clipboard if Windows denies the isolation setup.

No third-party UI framework or web view is used. SQLite is the only application package dependency. Core regression tests also run on macOS/Linux:

```sh
dotnet run --project tests/Clipboard.Core.Tests -c Release
```

ZIPs include the .NET runtime, native SQLite library, licenses, an installation manifest with per-file SHA-256 checksums, and Install/Uninstall scripts. Extract the whole ZIP to run it directly. The optional **Install.ps1** installs for the current user and creates a Start shortcut. Quit the installed copy before replacing it. The scripts preserve `%LOCALAPPDATA%\Clipboard` and retain previous binaries for recovery.

## Releases and updates

Push a `vMAJOR.MINOR.PATCH` tag to publish a release. GitHub Actions uses the tag as the app and installer version, runs the Windows checks, and publishes both architectures with ZIPs and SHA-256 checksums. The **Release Windows packages** workflow also accepts a manual run to check installers without publishing. For a local ZIP with release checks enabled, use:

```powershell
./Scripts/publish.ps1 -Runtime win-x64 -UpdateRepository owner/Clipboard_windows
```

GitHub release builds check the Windows repository’s latest-release endpoint. Available updates open the release page after confirmation so the user can download and run Setup. Mac Sparkle updates are independent.

Compilation, core tests, package creation, and Windows runtime verification are distinct. See [VERIFICATION.md](VERIFICATION.md) for checks actually run and the remaining native Windows checklist.

[MIT License](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)
# Clipboard_windows
