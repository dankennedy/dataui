# Installing DataUi

DataUi is a single program with everything it needs built in: no .NET or other runtime to install.
Each release has a package per platform:

| Platform | Package |
|---|---|
| Linux (x64) | `dataui-<version>-linux-x64.tar.gz` |
| Windows (x64) | `dataui-<version>-win-x64.zip` |

Releases are on the repository's GitHub **Releases** page. The repository is private, so sign in
to GitHub to download, or use the GitHub CLI.

## Ubuntu 24.04 (and other Linux)

1. **Download** the Linux package, either from the Releases page in the browser, or with the
   GitHub CLI (`sudo apt install gh`, then `gh auth login` once):

   ```sh
   gh release download --repo dankennedy/dataui --pattern '*linux-x64.tar.gz'
   ```

2. **Extract and install.** No `sudo` is needed: it installs for your user only.

   ```sh
   tar -xzf dataui-*-linux-x64.tar.gz
   cd dataui-*-linux-x64
   bash install.sh
   ```

   This puts the app in `~/.local/opt/dataui`, adds a `dataui` command, and adds **DataUi** to
   the applications menu.

3. **Install any libraries it reports missing.** At the end, `install.sh` lists any that the
   system lacks, with the command to install them. On Ubuntu 24.04 desktop most are already
   present; the full set is:

   ```sh
   sudo apt install libicu74 libfontconfig1 libsecret-1-0 libwebkit2gtk-4.1-0
   ```

   `libwebkit2gtk-4.1-0` is only for F1 syntax help, and `libsecret-1-0` only for saving passwords.

4. **Start DataUi** from the applications menu, or run `dataui` in a terminal. If the terminal
   says `dataui` is not found, log out and back in once (Ubuntu adds `~/.local/bin` to the PATH
   when it exists at login).

**Upgrading:** download the new package and run `bash install.sh` again. Your connections and
history are kept.

**Uninstalling:** `bash install.sh --uninstall`. Your connections and history are kept in
`~/.local/share/DataUi`; delete that folder too to remove everything.

## Windows

1. **Download** `dataui-<version>-win-x64.zip` from the Releases page and extract it.
2. **Install** it for your user (no administrator rights needed): in the extracted folder, run

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```

   This puts the app in `%LOCALAPPDATA%\Programs\DataUi` and adds **DataUi** to the Start menu.
   The app is not code-signed, so if you run `DataUi.exe` directly from the download instead,
   Windows SmartScreen may ask you to confirm (**More info**, then **Run anyway**).
3. **Uninstall:** `powershell -ExecutionPolicy Bypass -File install.ps1 -Uninstall`.

## Moving your connections to another machine

Passwords are encrypted for your account on each machine, so they never travel; everything
else does.

1. On the old machine, open the **⋯** menu at the top of the Database Explorer and choose
   **Export connections…**. Save the file (`dataui-connections.json`) somewhere you can copy
   from. It holds no passwords.
2. On the new machine, choose **⋯** → **Import connections…** and pick the file. Connections keep
   their folders; importing the same file again updates them rather than adding copies.
3. The first time you open each connection, DataUi asks for its password (and saves it if the
   connection is set to), or for an Entra connection, asks you to sign in.

Saved passwords go in the operating system's secure store: Windows' data protection, the macOS
Keychain, or on Linux the desktop keyring (GNOME Keyring on Ubuntu, unlocked when you log in).
Without a keyring, DataUi keeps passwords only until it closes.

To move query history and the cached schemas as well, copy the whole data file instead, with
DataUi closed on both machines:

| From | To |
|---|---|
| Windows: `%LOCALAPPDATA%\DataUi\dataui.db` | Linux: `~/.local/share/DataUi/dataui.db` |

Do not copy `dataui.secrets`: it can only be read on the machine that wrote it.

## Restoring databases

**Restore database…** runs each vendor's own restore tool, which is installed separately; the
restore dialog shows how. See [restoring-databases.md](./restoring-databases.md).
