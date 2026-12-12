# Free Video Studio — What's New & Release Changelog

What people who use Free Video Studio read: plain-English notes about what changed for them. The latest 5 releases are kept here; older ones move to [`CHANGELOG_ARCHIVE.md`](CHANGELOG_ARCHIVE.md) and are never deleted. Every version heading here is a published release (RELRECORD_01).

> **How this file works (RELNOTES_01 — full rules in [`09_DISTRIBUTION_AND_RELEASE.md`](09_DISTRIBUTION_AND_RELEASE.md#DIST-RELEASENOTES)):**
> new notes go under `## Upcoming` — never under a guessed version number. One bullet per user-visible change, `**Headline:** one or two plain sentences`; merge with an existing bullet instead of adding a near-duplicate; at most 15 bullets, each under 320 characters; no backticks, code, file names or engineering tags.
> When an official release is published, `## Upcoming` becomes that release's GitHub notes and the "What's new" on the in-app update card, is renamed to `## v<version> — <date>`, and a fresh `## Upcoming` appears. Technical details belong in [`changes.md`](changes.md).

---

## Upcoming

- **See How Far The AI Has Got:** Every AI job shows a big progress bar with the current step and the time left. AI buttons carry a small computer icon. Pick the AI inside AI ZOOM and AI CAPTIONS. Plans show no extra charge. Magic Wand, music and post ideas reuse earlier answers and say what to do when they fail.

- **Use Your Own AI Plan:** Pick Claude, ChatGPT or Google for the app, or add another Claude account. When a limit is reached, see when it resets and continue with another AI from the last finished part. You can retry a Merger kill scan. The development app opens again.

- **Projects Keep Everything:** Saved projects remember your cover frame, fade choice and sound track, and keep your edits safer when closing, undoing, relinking a moved video or when another program has a file open. A newer project never opens its older backup, and a failed crash restore keeps your last session.

- **Sounds Like Any Other Player:** Videos recorded in mono now play and export at their real level instead of 3 dB quieter, surround videos sound the same in the preview and the file, and the Windows Volume Mixer and headset keys can lower the app again.

- **Choose The Sound Track:** If a video has more than one sound track, like game sound and your microphone, the app asks which one to use. The preview, the loudness matching and the export all use your choice, and your project remembers it. The app now needs a processor from about 2009 or newer.

- **Same Sound Everywhere:** Meme sound in previews is as loud as in the export, and each meme keeps its Music continues or stops choice. The Speed Editor and Voice-Over Studio use your Video volume, merger freeze sounds match each clip, a muted preview stays silent, and Apply waits for the last voice take.


- **Previews Closer To The Export:** Preview music fades and blends between songs like the export, and Video Merger music keeps in step. Switching between slow and fast parts no longer freezes or skips the picture. The Speed Editor, Voice-Over Studio and Video Merger say when the exported sound will differ.

- **New Sound Effects:** Click sounds are evened out and follow the main volume. New sounds for undo, redo, snapping, starting an export, dropping a video and warnings. Pick a style in Settings, Sound & Music, and press play to hear each one. Sounds come back on their own when you plug in a speaker.

- **Gentler Quality Dial In The Merger:** QUALITY now lowers the file size step by step (95% really makes a file about 95% the size), and its label tells you how the result compares with your own videos, like "Looks the same" or "Softer".

- **Clearer Buttons, Fewer Questions:** PROCESS is now EXPORT, tools end with APPLY or BACK TO EDITOR and have one name each: Crop Tool, Speed Editor. Ctrl+O opens a video, Ctrl+E exports. Opening a tool no longer asks first, Clear All in the Merger can be undone, and errors hide the technical text under Details.
- **Easier To Read Messages And Zoom Choice:** Messages are solid cards with an icon and a colour that says what happened, stay at least 3 seconds near the top, and use plain words. The zoom style box is bigger and readable in Light theme: Snap or Glide, with a preview when you point at one.

- **Merger And Music Fixes:** After two or more videos, a green MERGE VIDEOS button with the count sits on its own line. The Merger shows them at once and draws game overlay boxes in the right places. In Add Music, pressing Play before your part of the song no longer freezes the picture.

- **Your Own Title On Merged Videos:** The Video Merger has a new NEW CANVAS TEXT switch. Turn it on to remove the old text at the top of every tall video, and type your own text to put there instead, or leave it empty for a clean top.

- **AI Captions Tell The Story:** AI COMMENTARY sees the whole edit, including joined clips. It can wait for a quiet gap during a Fortnite escape or decision. Pick a video type and style, then review each line. The AI now knows where a line can fit. If none fits, the app says why and what to try.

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

## v2026.11.23.0836 — 2026-11-23

- **AI Commentary Captions, Clarified:** Writes timed on-screen captions in fewer, bigger pieces, so it is faster and follows the whole story. It says plainly what the AI is doing and why it waits, shows whether your AI hears game audio, and right-click rewrites a line. Online-only buttons are dimmed in PC-only mode.
- **AI Smart Zoom:** Pick who to follow across three clear pictures, check, then Keep, Fix Tracking or Discard. Following now always runs on your PC (faster, steadier, any length), the camera no longer pumps on tracker wobbles, lost targets are searched for again, and the bottom HUD stays clear.
- **One Simple AI Setup, Windows That Fit:** Three steps: open the key page, come back, connected. The free Google key is recommended; Claude Pro/Max and ChatGPT plans cannot be used here yet. Windows fit your screen, open where you work and return if a monitor is unplugged. Video Quality starts at Good+.
- **AI Kill Tracker:** Marks your kills with a red ✕, fast: your PC finds the likely moments and the AI only confirms them. Cheap scans start by themselves, except on Google keys, which wait for your click so your free daily requests are kept, and show how many you used today. Failures say why.
- **Viral Post Helper:** Activates only when you click Instagram, YouTube, or TikTok on the finished screen (never on WhatsApp or by itself when the popup opens), can be turned off in one click or in Settings, and follows your exact chosen AI model. A share button that cannot open the site now says what to do instead.
- **AI Music Auto-Fit:** Shows the cost first, live steps and seconds, and can be cancelled. Your PC listens to your songs first (energy, beat), so the AI picks by sound, not just by name. Works with Merger timelines, and Ctrl+Z puts your songs back.
- **Simpler Add Music:** Pick a song, pick where it starts, done. The whole song and video are always shown to scale, side by side. Mark Start, Play and Mark End sit under them; Undo glows after a cut. Each step remembers its own window size and place.
- **What You Hear Is What You Get:** Every screen plays your music, voice and memes together, like the saved video. Speed changes no longer make music or voice stutter. Voice slider goes to 150%. Film pictures load in the background, so tools open fast. The Speed Editor no longer locks up after an update.
- **Video Merger Upgrades:** Drag clips to reorder. AI captions stay with the merge and burn into exports. Selected clips move or delete together, blocks across two clips split cleanly for AI tools, and choosing WhatsApp or another finish action closes cleanly without reopening the main window behind it.
- **Timeline Markers, Menus & Credits:** Mark End pauses on the chosen point and Play continues past it; markers scrub smoothly. File › Open Recent lists your projects, each menu command appears once, labels are bigger, Esc closes error and finished dialogs, and videos are opened, never uploaded.
- **A Much Shorter Settings Window:** One simple choice per idea: updates, click sounds, how new videos start, one save folder and file name, one AI company. Light theme is readable (timeline clocks too), and errors say what to do in plain words. Old temporary files are now cleared automatically.
- **Know What's New, Before and After You Update:** The update card lists what the new version brings, the first start after updating shows it again, and Settings › About opens the full notes. A ready update installs when you close the app and Pause stays paused. An update that can't download by itself says so.
- **Open Source, Safer Updates, No Lost Work:** Free software (GPL v3), no tracking. Updates verify and roll back on faults. You are asked before losing edits, crashes restore your work, a newer setting is never undone, and saved projects reopen with their own video, music, freeze frame and text.
- **Movie-Style Freeze Frames:** Freezes ring the Church Bell, which fades as the picture moves on, or pick Cinematic Dramatic Slow-Down in Settings › Sound & Music (press Play to hear it). It plays just below your video's own volume, the same on every screen and in the export. Your last freeze length is remembered.
- **Memes, Rebuilt:** Memes stay where you put them, match the final video, and play on the main screen too. The picker previews, trims, positions and styles memes; corner memes drag and lower game sound; kept music starts and stops on time. Starter memes and songs are now original or Creative-Commons, credited.
