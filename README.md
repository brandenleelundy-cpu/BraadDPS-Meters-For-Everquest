# BraadDPS-Meters-For-Everquest
BraadDPS Meters for Everquest


BRAAD DPS - a damage meter styled to match "Lords of EverQuest" by Drakah
=========================================================================

START
  1. Double-click BraadDPS.exe (keep this folder inside your EverQuest folder).
  2. In game, logging must be on. If the meter stays empty, type:  /log on
  3. Run EverQuest in windowed mode. Nothing can draw over exclusive full screen.

USE
  Drag anywhere           move it
  Drag bottom-right       resize it
  Click a name            see that player's damage by ability; click again to go back
  <  >                    look back through earlier fights
  Session                 everything since you started the meter
  Copy                    puts a one-line summary on the clipboard
  Right-click             character, text size, opacity, lock, reset, close
  X (top right)           close

HOW IT COUNTS
  DPS = damage divided by the length of the whole fight, so everyone is ranked on the same clock.
  Pets and warders count toward their owner. Named pets are recognised once they say
  "Attacking ... Master" to you, or after /pet leader.
  Thorns and other damage shields count for whoever wears them.
  A fight ends when everything is dead, or after 12 quiet seconds.
  It only sees what your log sees. Damage from far-away players, or anything hidden by your
  in-game chat filters, is not in the log.

It only reads the log file. It does not touch the game, its memory or its network traffic.
Your skin is not changed. To uninstall, delete this folder.

CREDITS
  Window art: Lords of EverQuest interface by Drakah, shakahr.com. It is loaded from your own
  installed copy (uifiles\drakah_intg_loe) and is not included here.
  Source code: BraadDPS.cs
