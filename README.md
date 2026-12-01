# Enigma Control 4.1.0

Home opens with shortcuts to displays, sound, Snap, Recorder, Clip and scenarios. Use the grouped sidebar, section links, or Ctrl+K to find tools. Profiles and automatic scenarios have separate pages.

## Запуск / Getting started

Сначала установите [Enigma Hub 1.4.0+](https://github.com/d4rv1n17/Enigma-Hub/releases/latest), затем выберите Control в каталоге Hub. Он управляет установкой, проверкой файлов, обновлениями и удалением. Уже установленную переносимую версию можно подключить в библиотеке. Данные остаются в прежней папке. Ярлыки и фоновый автозапуск запускают продукт через Hub. Закрытие окна сворачивает Control в трей; перед обновлением выберите «Выход» в его меню. В пакет Windows x64 входит .NET, FFmpeg для записи устанавливается отдельно.

Install Enigma Hub 1.4.0+ first, then install Control from Hub's catalog. Hub manages verified downloads, installation, full-package verification, updates and removal. Existing portable installs can be connected. Shortcuts and Windows background startup launch through Hub without requiring an account or internet for installed apps. Background startup leaves Hub hidden. Closing Control hides it in the tray; use Exit before updating. The Windows x64 package includes .NET, but video recording requires a separately provided FFmpeg.

Open **About → Start the guide** for a short introduction to displays, Snap, Recorder, Clip, scenarios and shortcuts.

Open **Scenarios → Manual scenarios** to combine a saved display layout, an audio profile, capture mode, microphone and screenshot destination. Launch a scenario from the tray or `Ctrl+K`, or assign it to the scenario shortcut (normally `Ctrl+Shift+8`). Confirm any display changes before the scenario applies its remaining settings.

Set up **Automatic scenarios** on the Scenarios page. Give an app rule the executable name, such as `game.exe`. The rule applies audio and Snap while the app runs. Closing it restores the settings that still match the rule. Display rules offer a scenario from the tray when the selected display connects. Applying a display layout requires confirmation.

Open **Audio → Volume mixer** for volume and mute controls for active app sessions on the default Windows output.

Open **Enigma Overlay** from the tray or press `Ctrl+Shift+F9`. Use the Audio, Capture and Workspace widgets over the desktop or a borderless game. Pinned widgets reopen at their saved positions. Use the monitor button to move one to the next display.

## Enigma Snap

- Screenshots work without FFmpeg. Drag to select a single region across one or more monitors, or capture all monitors, a single monitor, or the visible area of a window. Multi-monitor screenshots preserve the Windows arrangement, with black space where no monitor is present. Window video capture records the starting coordinates, so keep the window in place. Protected content and exclusive fullscreen may not be capturable.
- **Capture to clipboard** (`Ctrl+Shift+7` by default) opens Snap’s quick capture panel. Select an area, a visible window, one monitor, or all monitors, then paste with `Ctrl+V`. Snap skips disk and its capture history and tells Windows and Clip to exclude the image from clipboard history.
- **Text from screen** (`Ctrl+Shift+F10` by default) recognizes text from a selected region using the Windows OCR languages installed on the PC. Paste the result with `Ctrl+V`. The screenshot is passed in memory and left out of Snap and Clip history.
- Use **Capture and pin** or **Pin screenshot** in the editor to put an image above other windows. Drag its header to move it, resize from the bottom-right grip, and use the slider to adjust the image’s opacity. Press `Esc` in the pinned window to close it.
- Edit a screenshot with arrows, frames, step numbers, crop and solid redaction. Copy, export or save an edited copy. The original in the local capture history remains separate. OCR uses Windows recognition languages and recognises images locally.
- Recording, trimming and replay require a local FFmpeg build with `gdigrab`, DirectShow, H.264 and AAC. The app checks for `ffmpeg.exe` next to the executable and on PATH. Microphone and system audio are off by default and can be selected separately. The Windows system-audio option captures the default output at the start of recording.
- **Recorder** has its own capture source, frame rate, video height, quality, encoding speed, cursor setting and audio inputs. It records MP4 (H.264) using local FFmpeg. Choose 15, 30, 60 or 120 seconds for the replay buffer. Saving waits briefly for the current segment to finish. Stopping the buffer removes its temporary segments.
- A bug report can be copied as Markdown or exported as a ZIP with its attachment. The app does not host links or upload captures.

## Enigma Clip

- Create **Clip collections**, add entries from history, and send a collection to the existing paste queue in the order you added its entries.

- Enable clipboard history on the Clip page. It stores text, web links and images locally with encryption tied to the current Windows account. Pause it from the tray, exclude processes by executable name, and set retention for unpinned records.
- Search, pin, open a Snap original, fill a template with fields such as `{version}`, or queue items. Quick search offers Enter to paste and Shift+Enter for plain text. If Windows blocks the paste, the item is available through the clipboard.
- Default shortcuts use Ctrl+Shift: 1 screenshot, 2 record/stop, 3 save replay, 4 Clip search, 5 paste next queued item, 6 recording marker. Change or disable these bindings under Shortcuts.

## Displays

- Drag any display to change its position. Hold Alt to disable snapping. Arrow keys move the selected display one pixel, or ten with Shift.
- Identify shows numbered overlays on the physical displays. Coordinates and placement buttons offer precise positioning.
- Select a display to preview its resolution, refresh rate, orientation and primary status. Select Apply and confirm within 15 seconds to keep the change.
- Save full arrangements from Profiles. Previewing an arrangement requires the same connected displays.
- Enable **Start with Windows** in Settings to start the app in the tray. Launching Enigma Control leaves existing Windows startup settings alone. The intro plays the first time the window is opened and can be previewed or disabled in Settings. Interface animation follows Windows motion preferences.
- Volume buttons, shortcuts and tray commands change volume by one percentage point. Save named audio profiles with volume and mute state, then apply them from the Audio page or tray.
- The volume indicator can be disabled in Settings. The previous audio settings can be restored from the Audio page.
- Preview the previous confirmed layout or a saved arrangement before applying. The tray includes quick access to saved layouts.

Interface languages are Russian, English, Spanish, German and French.

Press `Ctrl+K` to search for actions, pages and named profiles. Arrow keys select a result, Enter runs it and Escape closes the search.

The Profiles page exports display, layout and audio profiles, scenarios, rules and the assigned scenario together as JSON. Import accepts the original profile-only format and keeps existing entries on conflict. Imported rules retain their enabled state. Display profiles still require the matching connected displays.

Settings use an atomic save in the EnigmaControl folder under LocalAppData. A settings backup keeps the previous valid file. Enigma Control shows a notice when it loads a backup, detects a damaged file, or cannot save changes.

## Build

```powershell
dotnet build EnigmaControl.csproj -c Release
dotnet publish EnigmaControl.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o bin\HubPackage
dotnet build tests\Control.Checks\Control.Checks.csproj -c Release
dotnet tests\Control.Checks\bin\Release\net10.0-windows\EnigmaControl.Checks.dll
```

Preferences and workspaces are stored under `%LOCALAPPDATA%\EnigmaControl`. The app reads existing Enigma Pivot orientation profiles and settings when migrating.
