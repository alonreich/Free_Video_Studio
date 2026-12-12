# Free Video Studio — Older Release Notes

Older release notes, moved here from `CHANGELOG.md` so it stays short (RELRECORD_01, `09_DISTRIBUTION_AND_RELEASE.md` DIST-RETENTION). Nothing here is ever deleted; the release build adds to the top of this file.

> **RELRECORD_01 — v2026.11.23.0836 WAS published on 2026-11-23, but its GitHub release and tag were later deleted** (checked 2026-12-12). Its release commit and its release-notes commit are on `main`, and FvsBuild promotes the notes only after a successful publish. Its installer is gone and cannot be rebuilt byte for byte. The section was moved here from `CHANGELOG.md` so the `Release records` CI check passes; it is kept as history (RETAINCOUNT_01).

> **RELRECORD_01 — the sections v2026.10.04.1120, v2026.10.08.1415, v2026.10.11.1830 and v2026.10.13.2238 have NO tag and NO release on GitHub** (checked 2026-10-18: the only published release is `v2026.09.26.1215`). They were written under version headings before the release gate existed, so `CHANGELOG.md` described downloads that never existed. They are kept as history only; what they describe ships with the next real release.

---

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

## v2026.10.13.2238
**What's New in This Release:**
- **No Surprise Restarts:** Choosing "Later" when an update is ready now defers the update until you close the app without unexpectedly reopening it.
- **Skip Directly from Update Card:** Added a "SKIP" button directly to the update notification card so you can skip unwanted releases in one click.
- **Disk Space Pre-Flight Check:** The updater now verifies you have enough free drive space before downloading update packages, preventing failed or corrupted downloads.
- **Metered Connection & Data-Saver Aware:** Background updates check network cost and honor data-saver preferences to avoid consuming mobile or metered bandwidth.
- **Stable & Beta Update Channels:** You can now choose between Stable releases and Beta/Preview releases in Settings › About.
- **Clear Rate-Limit Messaging:** GitHub API rate limits are now explained in plain language instead of being misreported as an offline network connection.
- **Safe Version Downgrades:** Running an older installer now asks for confirmation to proceed safely instead of throwing a hard error.
- **Fast Smart Updates from Clean Builds:** Previous release binaries are automatically cached from GitHub so binary delta updates are always generated.
- **Clean Local Development Builds:** Building locally with `--dev` no longer alters tracked version and project files.
- **Official 5-Release Retention:** GitHub official releases retain the latest 5 versions for download; the local `compiled\` folder strictly holds only the latest installer.
- **Corrected System Path:** Fixed storage path display in Settings to accurately show `%LOCALAPPDATA%\FreeVideoStudio`.

---

## v2026.10.11.1830
**What's New in This Release:**
- **Smoother Timeline Playback:** Optimized the preview rendering pipeline for stable 60 FPS playback during scrubbing and edits.
- **Instant Audio Waveforms:** Waveform peaks render instantly during linear and granular speed edits.
- **Faster Export Times:** Enhanced FFmpeg export filtergraph for 9:16 mobile montages with hardware acceleration.

---

## v2026.10.08.1415
**What's New in This Release:**
- **AI Smart Zoom Tracking:** Added Google Gemini-powered subject tracking for intelligent portrait reframing of widescreen clips.
- **HUD Avoidance:** Smart framing automatically avoids vital on-screen elements such as health bars and mini-maps.
- **Offline Reliability:** Automatic offline fallback ensures edits continue smoothly even when internet access drops.

---

## v2026.10.04.1120
**What's New in This Release:**
- **Video Merger Loudness Leveling:** Auto-levels audio across multiple stitched video clips so volume remains consistent.
- **Thumbnail Intro Scraping:** Automatically removes cover frames when joining gameplay highlights.
- **Rock-Solid Session Recovery:** Crash recovery now preserves your complete project layout, trim points, and audio settings.
