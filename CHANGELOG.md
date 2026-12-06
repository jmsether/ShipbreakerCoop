# Changelog

## 0.6.0 (fork)

- New: other players' astronauts move. Hovering, they hold their legs drawn up a little and drift slightly instead of standing frozen. Flying forward they lean into it and their legs trail; backing off or sinking they pull their knees up; flying sideways and turning they bank. The arm with the tool hangs down until a rope or a beam is out.
- Less clipping through floors, ceilings and ship parts. In the game a player's body is a ball 64 cm across; the figure is 1.9 m tall and used to hang below that ball, so it stood 1.4 m deep in whatever the player rested on. The figure now sits around the player's real position, looks how much room there is above and below, pulls its legs up and shifts to fit. Standing on a floor it goes about 10 cm into it, not 1.4 m; under a low ceiling the helmet stays below it; where even the crouched figure cannot fit (less than 1.4 m between floor and ceiling), what does not fit is shared between both sides.
- Still possible: the figure only looks up and down. A wall or a ship part beside, in front of or behind a player can still be clipped by an arm, the backpack or the tool, and players' figures still pass through each other.
- Ropes and beams start at the hand tool wherever the arm is, and the name tag follows the figure.
- A teammate who is suddenly more than 10 m from where their figure is drawn appears there at once; the figure no longer slides across the ship to catch up.
- The simple figures (the switch in the F7 window) are placed by the same rule, but they have no joints and cannot pull their legs up.
- Only the drawing changed. What players send each other is the same, so 0.6.0 works with 0.5.5 to 0.5.9, and each player sees the moving figures as soon as their own game has 0.6.0.
- Not seen with two players yet: this was checked on one PC, with made-up players and made-up floors and ceilings at the main menu. How it looks inside a real ship, with a real player's movement arriving over the network, is still to be seen.

## 0.5.9 (fork)

- New: co-op is in the game's own menus. The main menu and the profile screen have a "Join friend" entry, and the pause menu (Esc) has "Co-op". Both open one panel in the game's own style.
- For friends: "Join friend" lists the Steam friends who are hosting, with a JOIN button for each. After joining, the panel shows who is in the lobby. As soon as the host has a ship open, the game loads a bay for you and the host's ship is put in it; when the session ends you are back at the menu. You no longer have to start Free Play first. A Steam invite, or "Join Game" in the Steam friends list, does the same from the menus. If you join while you are already in a Free Play bay, everything works as before.
- For the host: in the bay, press Esc and choose "Co-op" to start a session, invite friends, see who is in the lobby and where each player is (in the ship, loading, not in the shift), and stop hosting. You can also start hosting from the main menu before you load a shift; friends who join then wait in the lobby until your ship is there.
- New: a line in the top-left corner is always there and says that the mod is loaded and what it is doing: "CO-OP 0.5.9 READY", "HOSTING 2/4", "WITH <host> 2/4", or a warning when Steam is not connected or a part of the mod could not start.
- CANCEL while a join or a new session is still being set up is final: Steam's late answer no longer brings the session back.
- The F7 window is still there, with all its settings and buttons.
- Not tried with two players yet: this was tested on one PC, with made-up friends in the list and a join that fails on purpose. If "Join friend" leaves you waiting at the menu, start Free Play with any ship and join again, which is the way it worked before.
- Works with 0.5.5 to 0.5.8 (same protocol). A host on an older version does not say whether a shift is open, so a friend who joins from the menu is taken into a bay right away.

## 0.5.8 (fork)

- New: the mod updates itself. When the game starts it asks GitHub whether there is a newer version; if so it downloads it, checks it against GitHub's checksum as the installer does, replaces its own file and tells you to restart the game. The new version is used from the next start. Nothing else is installed or changed, and the game is not held up while it checks. If the version you have is withdrawn, it goes back to the one before it in the same way.
- It is on by default. "Update the mod automatically" in the F7 window switches it off; then nothing is contacted. When it is on, GitHub sees your IP address and which version of the mod is asking, nothing else.
- If the game did not get going the last time (it crashed, or was closed in its first minute by force), the mod looks for a newer version before loading the rest of itself. That start can take up to about eight seconds longer.
- If a join is refused while an update is waiting for a restart, the mod now says so.
- From this version on you normally don't need the installer any more; keep it for a first install or a repair. The player guide and changelog.txt in the game folder are only refreshed by the installer; the newest changes are always on the Releases page.
- Works with 0.5.5 to 0.5.7 (same protocol).

## 0.5.7 (fork)

- New: a reminder when players in a session have different mod versions. A notice appears when a player joins. After that, for as long as it is true, a short line stays under the co-op status at the top of the screen and the F7 window says who has which version ("0.5.6 or older" for builds from before this one, which don't say). It only needs 0.5.7 on the PC that shows it, and it never stops anyone from joining.
- On-screen notices that are longer than one line are now shown in full, not cut off.
- The host's log now says which mod version each friend joined with; a friend's log says the host's.
- Works with 0.5.5 and 0.5.6 (same protocol); nothing else changed.

## 0.5.6 (fork)

- New: other players appear as an astronaut again, not as the simple figures this fork's builds showed so far. White suit, dark visor, a backpack with thrusters and a hand tool; the helmet stripe, shoulders, arm and leg bands, knee pads and backpack panel are in each player's colour. It is the fork's own model, made by a script in the source. The F7 window can still switch back to the simple figures.
- Nothing else changed: the game plays as in 0.5.5, and 0.5.6 can connect to it. A player sees the new figures as soon as their own game has 0.5.6, so update everyone as usual.

## 0.5.5 (fork)

Fixes from the first two-player session with the fork. None of them changes how 0.5.5 talks to 0.5.4.1 or 0.5.4 (same protocol), but each fix only works where both players have it, so update everyone.

- Fixed, for friends: a piece you bumped with your own body, or carried in your hands, snapped back to where it had been, often straight into you. It is now yours while you touch or hold it, the same as a grappled piece. Pieces too heavy for you to move, and pieces the host is holding or already moving, stay the host's: brushing against something in the host's hands no longer tugs it away from them.
- Fixed, for friends: a piece you had grappled or tethered for more than two seconds could jump back to where you picked it up the moment you let go.
- Fixed, for friends: a cut that melts a part instead of slicing it (cut points and small parts hit with the cutter, anything melted with the stinger, burnt-out parts) showed nothing until the part vanished seconds later. The host now says when the melt starts, and it glows and fades for everyone as it does for the host.
- Fixed, for friends: the salvage goals bar at the top only counted what your own PC's furnace happened to process. It now shows the host's numbers, and during the host's Career shift it shows the milestone markers too.
- New in the host's log, for tracking down the remaining desyncs: a friend's "Sync stats" line is copied in every 30 seconds ("From <name> ..."), so one log shows both sides; "Feedback" says how long the host took to show a friend's cuts and melts; "Desync check" lines name pieces a friend is moving that are fixed or joined differently for the host; counters say what the game did with each of a friend's cuts.
- Not fixed yet: a piece that is loose for one player and still attached for the other. The new log lines are there to find out which of several causes it is.

## 0.5.4.1 (fork)

- Built from the 0.5.4 source. Connects with 0.5.2, 0.5.3 and 0.5.4 (same protocol), and nothing changes in how the game plays.
- New, for measuring before the network code is changed: every 30 seconds in a session a "Net stats" line goes into the log. It shows bytes and packets per second for each kind of message, sent and received, the frame rate, whether Steam relays the connection, and how much is still waiting to be sent. The "Sync stats" line also counts how many pieces the host streams.
- Other players appear as simple figures. The original astronaut model can't be included in builds made from the public source. (0.5.6 brings an astronaut back.)

## 0.5.4

- Fixed: cut points a friend melted with the stinger often stayed on their screen, even though the piece was already loose for the host. A lookup of a destroyed part removed its record before the host had announced it.
- Fixed: things a friend threw or let go of slowed to a crawl a moment later. The host kept steering them toward the last reported position after the updates stopped.
- While the host is in the hab, on the shift summary or loading, friends now wait for the next ship instead of staying on the old one.
- Fixed: the 0.5.2 download on GitHub called itself 0.5.3 and showed other players as simple figures instead of astronauts. A half-finished change to load the model from a separate file had been included by mistake. The Nexus download was not affected.
- Thanks to the player who tracked down the first two bugs and sent fixes.
- Works with 0.5.2 and 0.5.3, but the fixes need the host on 0.5.4, so update everyone.

## 0.5.2

- New: power breaker boxes and pickups (oxygen and fuel canisters, medkits, coolant cans, fuses) are shared too, as are other one-time objects on the ship. Refills, damage, money and achievements stay with the player who pressed the button.
- Everyone needs 0.5.2: it can't connect to 0.5.1 or older.

## 0.5.1

- New: door switches, airlock / room pressure panels and space truck part extraction are shared. If two players press panels for the same door or airlock at nearly the same time, each PC carries the presses out one after another, so the door ends up the same for everyone.
- Explosions are shared even on PCs where the mod can't hook the game's explosion code (the log said "Could not hook ElementalUtils.MarkGroupAsExploding").
- 0.5.1 couldn't connect to 0.5.0 or older.

## 0.5.0

- New: shared career. When the host is in a Career shift, friends use the host's upgrades and money and play by Career rules (see the readme).
- Dying no longer drops you out of the shared ship while the death screen is up.
- Host and friends should all update. Older versions can still connect, but without the shared career.

## 0.4.1

- Fewer stuck pieces: if a piece is loose for the host but still attached to the ship for a friend (or joined to different parts), the friend's game now notices, asks the host which parts belong together, and fixes it. Each fix is written to the log as "Repaired piece #...".
- Joint breaks that refer to pieces cut differently on a friend's PC are no longer turned into "break everything", which could knock extra parts loose.
- The first save backup is now labelled "first backup (always kept)" as the readme says (0.4.0 called it "before co-op mod"; those are still kept).
- New counters in the "Sync stats" log lines to make bug reports clearer.
- Works with 0.4.0, but update everyone to get the fixes.

## 0.4.0

- Other players now appear as an astronaut, with suit accents in their player colour. Tool beams and ropes start from the astronaut's right hand. (The Space Engineers astronaut from 0.3.0 is gone.) You can switch back to the simple figures in the F7 window.
- New: automatic save backups (see above).
- Hardened against malformed network data.
- Works with friends on 0.2.0 or 0.3.0, but update everyone to see the same thing.

## 0.2.0

- You can now see other players' grapple ropes, tethers, stinger beams (with sparks and the orange melt glow on the part) and splitsaw shots. These use the game's own rope, beam and spark effects.
- Player figures no longer pick up a glowing material.
- Host and friends must all update; 0.2.0 can't connect to older versions.

## 0.1.1

- Fixed: cut points melted by a friend's stinger now melt on the host too (this caused pieces to be loose for one player and attached for the other).
- Fixed: the game's repeated "piece came loose" events were relayed thousands of times, which could make pieces stutter on friends' screens.
- New: resting pieces are slowly re-checked against the host and put back if they drifted.
- New: every 30 seconds a "Sync stats" line goes into the log, so bug reports show what went wrong even without detailed logging.
- Host and friends must all update; 0.1.0 and 0.1.1 can't connect to each other.
