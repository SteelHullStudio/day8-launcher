DAY8 LAUNCHER FOR LINUX AND STEAM DECK
The free mod launcher for 7 Days to Die
https://day8.steelhullstudio.nl/launcher/


======================================================================
  THE EASY WAY: INSTALL WITH ONE LINE
======================================================================

  Open a terminal (Steam Deck: desktop mode, Konsole), paste this line
  and press Enter:

curl -fsSL https://day8.steelhullstudio.nl/downloads/launcher/install.sh | bash

  That is all. The launcher starts by itself. From now on you find
  "Day8 Launcher" in your app menu and on your desktop.

  You need no root. The line gets the newest launcher by itself, so you
  can throw this download away afterwards.

  What the line does: it runs our install script. That downloads the
  launcher from our own site, checks that the file is the right one and
  puts it in ~/.local/share/day8/launcher. Read it first if you like:
  https://day8.steelhullstudio.nl/downloads/launcher/install.sh


----------------------------------------------------------------------
  OR: USE THE FILE IN THIS DOWNLOAD
----------------------------------------------------------------------

  Unzip it, then in a terminal in that folder:
    chmod +x Day8Launcher-linux-x64
    ./Day8Launcher-linux-x64

  Is your file really ours?
    sha256sum Day8Launcher-linux-x64
  shows this number for launcher {version}:
    {sha256}
  You find the same number in SHA256SUMS at
  https://github.com/SteelHullStudio/day8-launcher/releases


----------------------------------------------------------------------
  GOOD TO KNOW
----------------------------------------------------------------------

  - You need 7 Days to Die on Steam; it runs through Proton. Tested with
    game version 3.5.
  - The launcher downloads what a server needs and starts the game from
    a profile of its own. Your normal game and your Mods folder stay as
    they are.
  - It keeps itself up to date.
  - Day8 is a code mod, so the game runs without EAC.
  - The source code is open:
    https://github.com/SteelHullStudio/day8-launcher

  Help:     https://day8.steelhullstudio.nl/docs/launcher-help/
  Forum:    https://day8.steelhullstudio.nl/forum/
  Website:  https://day8.steelhullstudio.nl/
