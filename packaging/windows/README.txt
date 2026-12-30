DAY8 LAUNCHER FOR WINDOWS
The free mod launcher for 7 Days to Die
https://day8.steelhullstudio.nl/launcher/


======================================================================
  THE EASY WAY: INSTALL WITH ONE LINE, WITHOUT WINDOWS WARNINGS
======================================================================

  1. Right-click the Start button and choose Terminal.
     (Older Windows: Windows PowerShell. Command Prompt, cmd, works too.)

  2. Copy this line, paste it there (Ctrl+V) and press Enter:

powershell -c "irm https://day8.steelhullstudio.nl/win/ | iex"

  3. That is all. The launcher starts by itself. From now on you find
     "Day8 Launcher" in the Start menu and on your desktop.

  You need no administrator rights. The line gets the newest launcher by
  itself, so you can throw this download away afterwards.

  What the line does: it runs our install script. That downloads the
  launcher from our own site, checks that the file is the right one, puts
  it in your own user folder and makes the two shortcuts. Read it first
  if you like:
  https://day8.steelhullstudio.nl/downloads/launcher/install.ps1


----------------------------------------------------------------------
  OR: USE THE FILE IN THIS DOWNLOAD
----------------------------------------------------------------------

  Before you unzip: right-click the zip file, choose Properties, tick
  "Unblock" at the bottom and press OK. Then unzip it and start
  Day8Launcher-win-x64.exe.

  Already unzipped, and Windows says "Windows protected your PC"?
  Click "More info", then "Run anyway".

  Why does Windows warn? The launcher has no signature yet, so Windows
  does not know who made it and warns about every new version. It does
  not mean that something was found in the file.
  What more than 60 virus scanners say about this very file:
  https://www.virustotal.com/gui/file/{sha256}

  Is your file really ours? In Terminal, in the folder with the file:
    certutil -hashfile Day8Launcher-win-x64.exe SHA256
  shows this number for launcher {version}:
    {sha256}
  You find the same number in SHA256SUMS at
  https://github.com/SteelHullStudio/day8-launcher/releases


----------------------------------------------------------------------
  GOOD TO KNOW
----------------------------------------------------------------------

  - You need 7 Days to Die on Steam. Tested with game version 3.5.
  - The launcher downloads what a server needs and starts the game from
    a profile of its own. Your normal game and your Mods folder stay as
    they are.
  - It keeps itself up to date.
  - Day8 is a code mod, so the game runs without EAC.
  - Smart App Control (Windows 11) blocks every program without a
    signature, also after the one-line install, and it has no list of
    exceptions. The install script tells you if it is on.
  - The source code is open:
    https://github.com/SteelHullStudio/day8-launcher

  Help:     https://day8.steelhullstudio.nl/docs/launcher-help/
  Forum:    https://day8.steelhullstudio.nl/forum/
  Website:  https://day8.steelhullstudio.nl/
