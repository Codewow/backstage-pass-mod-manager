Backstage Pass - Mods folder
============================

Drop mod zips here, then start the game. That's it.

 - A mod is a .zip with a backstage-mod.json file inside (or an unzipped folder
   with backstage-mod.json at its top). Plain BepInEx plugin .dll files work too.
 - Do not unzip mods into BepInEx\plugins yourself: the mod manager installs
   them there when the game starts, and removes them again when you delete the
   zip from this folder.
 - To update a mod, replace its zip with the new one (or use "Check for
   updates" in the in-game mod menu, F10).
 - To turn a mod off without deleting it, open the mod menu in the game (F10)
   and click Disable. Changes to code mods apply the next time the game starts.
 - Problems? Open the mod menu (F10): every mod shows its status, and mods that
   cannot be installed say why (missing dependency, damaged zip, ...).
   Details are in BepInEx\LogOutput.log.

Folders starting with a dot are the manager's own:
   .content   songs and other content unpacked from your mods
   .removed   mods you removed from the in-game menu (delete them whenever you like)
