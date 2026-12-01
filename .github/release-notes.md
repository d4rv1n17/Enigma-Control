# Enigma Control 4.1.0 — Enigma Hub

Install/update **[Enigma Hub 1.4.0+](https://github.com/d4rv1n17/Enigma-Hub/releases/latest)** first, restart it, then install Control from its catalog.

- Hub installs the whole verified ZIP package, checks SHA-256, updates with rollback, verifies all managed files and removes only application-owned files.
- Existing portable installations can be connected. Preferences, recordings, captures and encrypted clipboard history remain in the existing local data folder.
- Ordinary shortcuts launch through Hub. Windows background startup stays in the tray without showing Hub's main window. No account or internet is required to use installed products.
- Use **About → Open Enigma Hub** for update management. Exit Control from its tray menu before updating; Hub never force-closes a recording.
- Storage checks and null-name validation protect recovered settings; the recovery banner clears after a successful save.

Video recording/replay requires a local FFmpeg on PATH or next to the executable. FFmpeg is not bundled. Screenshots and local Windows OCR do not require FFmpeg.

Сначала установите Hub 1.4.0+ и перезапустите его, затем выберите Control в каталоге. Обновления проверяются Hub; перед установкой новой версии выберите «Выход» в трее Control. Данные сохраняются. Фоновый автозапуск работает без открытия главного окна Hub.
