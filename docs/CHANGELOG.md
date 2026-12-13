# Free Video Studio — What's New & Release Changelog

What people who use Free Video Studio read: plain-English notes about what changed for them. The latest 5 releases are kept here; older ones move to [`CHANGELOG_ARCHIVE.md`](CHANGELOG_ARCHIVE.md) and are never deleted. Every version heading here is a published release (RELRECORD_01).

> **How this file works (RELNOTES_01 — full rules in [`09_DISTRIBUTION_AND_RELEASE.md`](09_DISTRIBUTION_AND_RELEASE.md#DIST-RELEASENOTES)):**
> new notes go under `## Upcoming` — never under a guessed version number. One bullet per user-visible change, `**Headline:** one or two plain sentences`; merge with an existing bullet instead of adding a near-duplicate; at most 15 bullets, each under 320 characters; no backticks, code, file names or engineering tags.
> When an official release is published, `## Upcoming` becomes that release's GitHub notes and the "What's new" on the in-app update card, is renamed to `## v<version> — <date>`, and a fresh `## Upcoming` appears. Technical details belong in [`changes.md`](changes.md).

---

## Upcoming

- **AI Captions Talk You Through:** More captions that walk through the video. The check list opens straight away: type start and end times, set the AI voice volume, and choose to lower or EQ-carve game and music under the voice (off until you pick; remembered). EDIT CAPTIONS edits your lines.

- **Preview Before Opening:** Pick videos in a new window with a preview player, a clear Select File button, dates with times, a note when a folder has no videos, and Explorer keys like Alt+Left and Backspace. Pin folders and drag to select clips. Delete moves one video to the Recycle Bin and asks first for several.

- **Names With An Apostrophe:** If your Windows user name has an apostrophe, like O'Neil, videos with captions, merger text or freeze sounds now export instead of failing.


- **See How Far The AI Has Got:** Every AI job shows a big progress bar with the current step and the time left. All AI buttons share one AI icon. Pick the AI inside AI ZOOM and AI CAPTIONS. Plans show no extra charge. Magic Wand, music and post ideas reuse earlier answers and say what to do when they fail.

- **Use Your Own AI Plan:** Pick Claude, ChatGPT or Google for the app, or add another Claude account. When a limit is reached, see when it resets and continue with another AI from the last finished part. Retry a failed kill scan in one click; plans need no key in Settings. The development app opens again.

- **Projects Keep Everything:** Saved projects remember your cover frame, fade choice and sound track, and keep your edits safer when closing, undoing, relinking a moved video or when another program has a file open. A newer project never opens its older backup, and a failed crash restore keeps your last session.

- **Sound And Compatibility:** Choose game sound or microphone for multi-track videos and keep it in projects, previews, loudness matching and exports. Mono and surround levels match, Windows volume controls work again and the installer warns about unsupported processors from before 2009.


- **Same Sound Everywhere:** Meme sound in previews is as loud as in the export, and each meme keeps its Music continues or stops choice. The Speed Editor and Voice-Over Studio use your Video volume, merger freeze sounds match each clip, a muted preview stays silent, and Apply waits for the last voice take.


- **Previews Closer To The Export:** Preview music fades and blends between songs like the export, and Video Merger music keeps in step. Switching between slow and fast parts no longer freezes or skips the picture. The Speed Editor, Voice-Over Studio and Video Merger say when the exported sound will differ.

- **New Sound Effects:** Click sounds are evened out and follow the main volume. New sounds for undo, redo, snapping, starting an export, dropping a video and warnings. Pick a style in Settings, Sound & Music, and press play to hear each one. Sounds come back on their own when you plug in a speaker.


- **Clearer Buttons, Fewer Questions:** PROCESS is now EXPORT. Tools open at once; right-click a tool button to remove its work. No save question after export, a volume change or undo back. Crop Finish & Save and Settings Cancel just act. Speed Editor X asks first; Merger Clear All undoes. Updates are tested first.
- **Easier To Read Messages And Zoom Choice:** Messages are solid cards with an icon and a colour that says what happened, stay at least 3 seconds near the top, and use plain words. The zoom style box is bigger and readable in Light theme: Snap or Glide, with a preview when you point at one.

- **Merger And Music Fixes:** After two or more videos, a green MERGE VIDEOS button with the count sits on its own line. The Merger shows them at once and draws game overlay boxes in the right places. In Add Music, pressing Play before your part of the song no longer freezes the picture.

- **Merger Titles And Quality:** NEW CANVAS TEXT replaces the old text at the top of tall videos with your own title or a blank strip. QUALITY lowers file size step by step (95% aims for 95% of the size) and describes how the result compares with your videos.

- **Captions That Talk:** Choose a Female or Male English voice that runs on your graphics card. Set its volume in previews and exports. It pauses at … and can stress a highlighted word. New spoken captions stay within their chosen gap. If fewer words still won’t fit, the line stays on screen silently.

## v2026.12.01.2207 — 2026-12-01

- **Your Own Overlay Switches:** Every Crop Tools part gets its own named switch, saved per video. The teammates switch sets itself: on if the video has teammates, off if solo; your click wins. Hover one to light it up in the preview. Crop Tools adds NEW BLANK profiles and a game type. Left/Right jump 2 seconds.

- **Full Thumbnail in Chats:** Portrait videos now start with your whole thumbnail slightly smaller on a soft blurred border, so WhatsApp and text messages no longer cut off its top.

- **Easier Speed Editor:** The zoom box has a dark outline, side handles and a forgiving edge; arrows or +/− nudge it. It snaps to centre lines (Alt/Ctrl: free) and turns orange when blurry. The line above the video shows the next step and short notes. Freeze lengths show after FREEZE IMAGE. Top lane: half height.

- **Simpler AI Zoom:** Mark what to track in 3 to 6 pictures (Next image ↻ shows another one), set ZOOM LEVEL (up to 6×), press PROCEED, then keep or discard. The free PC AI keeps the target centred and cuts to it on fast dashes. New Soft Zoom In switch glides in and out. Add Music steps 2 and 3 open big.

- **Straight to the Video Merger:** After two or more videos, the finished screen offers VIDEO MERGER with them in order; once a video is done, leaving no longer warns you. Undo and Redo are now in the Edit menu, and the editor and Merger share the same speed buttons.

- **Add Music in the Merger:** Scrubbing the music screens no longer turns the video black after the first clip. Every clip now plays in the preview. Pressing Stop on a song preview always stops it, even right after Play.

- **Keyboard, screen readers and switches:** Controls name themselves and report values; the tour and shortcut list keep focus inside. Switches leave no shaded box. The light-theme volume number is easier to read, the side panel shows if your graphics card is used, and stopping an export offers Keep exporting.

- **Settings That Keep Their Word:** CANCEL really undoes your changes, and SAVE no longer undoes changes made elsewhere. A start quality you pick stays put (out of the box it follows your last video). AI company and keys are easy to find, every choice explains itself, and red warnings are readable in dark mode.

- **Smaller logs, clearer problems:** Each diagnostic log stays within 5 MB, even when the preview player keeps reporting an error. If a setting cannot be saved, or a project holds values that cannot be used, a notice now says so instead of failing quietly. The AI picture picker frees its memory when closed.

- **Steadier Preview, Tidier Messages:** The editor preview no longer starts black or flickers when resized. Messages over the video stack, similar ones share one bubble, smaller text. Tidier side panel. Sound no longer stutters before or after your marks. AI Zoom keeps working after you fix the tracking.

- **Meme Gallery:** Memes now show as a picture gallery with video memes and picture memes in their own sections, each with its length. The main screen uses the same gallery. One button downloads the whole free meme library at once.

- **Music Under Each Meme:** Each meme says "Music continues to play" or "Music stops!". Pictures keep the music by default, videos stop it, and your choice is remembered for that meme. No more popup question.

- **Safer Work:** After a crash your meme returns; a failed export folder keeps the video safe. A file another program briefly uses no longer opens an old backup or resets your crop layout. Damaged projects keep a good backup, emoji names stay readable, Undo of a start mark works and Open Recent never freezes.

- **Simpler Memes:** One Add meme button opens the same choices everywhere, remembers each style and shows where the meme will land. Choose Start, Here or End; drag two handles to keep the funny part. Preview with sound before adding. Select a meme in the Speed Editor for Preview, Change or Remove.

- **Cleaner Church Bell:** The freeze-frame bell no longer starts with a doorbell-like double ding. Two more bell choices, Mid Start and Late Start, are in Settings › Sound & Music for an even softer strike. Freeze sound exports use consistent file names across regional settings.
