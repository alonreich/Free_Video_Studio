using System;
using System.Collections.Generic;
using System.Linq;
using FreeVideoStudio.Core.Media;

namespace FreeVideoStudio.App.Services;

public static class AiCommentaryPrompts
{
    public const string CommentaryJsonSchema = "{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"start\":{\"type\":\"NUMBER\"},\"end\":{\"type\":\"NUMBER\"},\"text\":{\"type\":\"STRING\"},\"emphasis\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"STRING\"}},\"confidence\":{\"type\":\"NUMBER\"},\"event\":{\"type\":\"NUMBER\"},\"moment\":{\"type\":\"STRING\"}},\"required\":[\"start\",\"end\",\"text\"]}}";

    public const string CommentaryVoiceJsonSchema = "{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"start\":{\"type\":\"NUMBER\"},\"end\":{\"type\":\"NUMBER\"},\"text\":{\"type\":\"STRING\"},\"emphasis\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"STRING\"}},\"confidence\":{\"type\":\"NUMBER\"},\"event\":{\"type\":\"NUMBER\"},\"moment\":{\"type\":\"STRING\"},\"pron\":{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"word\":{\"type\":\"STRING\"},\"ipa\":{\"type\":\"STRING\"}},\"required\":[\"word\",\"ipa\"]}}},\"required\":[\"start\",\"end\",\"text\"]}}";

    public const double SpokenWordsPerSecond = FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.PerSecond;

    public const string SoundsJsonSchema = "{\"type\":\"ARRAY\",\"items\":{\"type\":\"OBJECT\",\"properties\":{\"start\":{\"type\":\"NUMBER\"},\"end\":{\"type\":\"NUMBER\"},\"what\":{\"type\":\"STRING\"}},\"required\":[\"start\",\"end\"]}}";

    public static string SchemaFor(bool forVoice) => forVoice ? CommentaryVoiceJsonSchema : CommentaryJsonSchema;

    public static string SchemaFor(bool forVoice, bool hearsSound)
        => hearsSound
            ? "{\"type\":\"OBJECT\",\"properties\":{\"lines\":" + SchemaFor(forVoice) + ",\"sounds\":" + SoundsJsonSchema + "},\"required\":[\"lines\",\"sounds\"]}"
            : SchemaFor(forVoice);

    public static string BuildPrompt(CaptionTone tone, CommentaryProfile profile, string language, string? customNotes = null, string? playbackNotes = null, bool canHearAudio = true)
        => BuildPrompt(CommentaryPersonality.FromPreset(CommentaryPersonality.PresetForTone(tone)), profile, language,
            customNotes, playbackNotes, canHearAudio);

    public static string BuildPrompt(
        CommentaryPersonality personality,
        CommentaryProfile profile,
        string language,
        string? customNotes = null,
        string? playbackNotes = null,
        bool canHearAudio = true,
        IReadOnlyList<double>? killTimesInPart = null,
        string? rewriteOf = null,
        string? storyNotes = null,
        bool forVoice = false,
        double stillsPerSecond = 2.0,
        string? soundNotes = null,
        IReadOnlyList<string>? otherLines = null)
    {
        ArgumentNullException.ThrowIfNull(personality);
        var mix = personality.Normalized();
        var ci = System.Globalization.CultureInfo.InvariantCulture;

        bool game = CommentaryProfiles.IsGame(profile);
        string senses = canHearAudio
            ? (game ? "You receive this clip as video WITH its game sound." : "You receive this clip as video WITH its sound.")
            : $"You receive this clip as still pictures, {stillsPerSecond.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} per second, each labelled with its time. There is NO sound: judge ONLY what is visually shown and NEVER claim you heard speech, voices, footsteps, {(game ? "gunfire sounds" : "music")}, or audio cues.";
        string onlyWhat = canHearAudio ? "visible or audible" : "visible";

        string intro = profile switch
        {
            CommentaryProfile.Fortnite => "You are the gamer playing this Fortnite match. Narrate what you are doing in real time in the FIRST PERSON (\"I\", \"me\", \"my\", \"we\").",
            CommentaryProfile.Everyday => "You are a witness watching this everyday video as it happens, telling a friend what you can see" + (canHearAudio ? " or hear" : "") + ". Speak in the present tense. You may say \"I\" or \"we\" as the person watching, but never pretend to be someone in the video.",
            _ => "You are the gamer playing this video game. Narrate what you are doing in real time in the FIRST PERSON (\"I\", \"me\", \"my\", \"we\").",
        };

        string perspective = profile switch
        {
            CommentaryProfile.Fortnite => "Perspective: Third-person camera. You are the player controlling the main character visible in the lower-center. You may use Fortnite words when they fit what is shown (storm, shield, knocked, builds, edits, loot, Victory Royale).",
            CommentaryProfile.Everyday => "This is NOT a video game. Describe real people, places, animals and things plainly. Never use video-game words.",
            _ => "Perspective: You are the player in the video. Do not assume which game this is: use only words that fit what is on screen, and never borrow names, items or slang from a different game.",
        };

        string languageLine = string.Equals(language, "Hebrew", StringComparison.OrdinalIgnoreCase)
            ? (game ? "Language: Hebrew. Write every line in Hebrew letters, in natural spoken Hebrew the way Israeli gamers talk. Keep game, weapon and item names as they appear in the game."
                : "Language: Hebrew. Write every line in Hebrew letters, in natural spoken Hebrew.")
            : $"Language: {language}. Write every line in {language}.";

        string notes = !string.IsNullOrWhiteSpace(customNotes)
            ? $"Additional user context: {customNotes.Trim()}\n"
            : string.Empty;

        string playback = !string.IsNullOrWhiteSpace(playbackNotes)
            ? $"How this clip plays in the finished video (times from the start of this clip):\n{playbackNotes.Trim()}\nKeep every line readable at the speed it is shown.\n"
            : string.Empty;

        string kills = killTimesInPart is null || !game
            ? string.Empty
            : killTimesInPart.Count == 0
                ? "Kill tracker: it found NO eliminations by you in this clip. Do not claim one.\n"
                : "Kill tracker: these eliminations by YOU really happened, at "
                  + string.Join(", ", killTimesInPart.Select(t => t.ToString("0.0", ci) + "s"))
                  + " (from the start of this clip). React to them at those times. Do not claim any other elimination.\n";

        string reasons = profile switch
        {
            CommentaryProfile.Fortnite => "your health or shield bar going down, how many enemies you can see, how far away the enemy is, a big hit landing, the enemy running low, the storm edge, reloading or running out of ammo. Say the reason as a plain, short observation (\"taking damage — repositioning\", \"he's weak — chasing for the knock\")",
            CommentaryProfile.Everyday => "what people are visibly doing, where they are, what changes in the scene, what moves toward or away from the camera. Say the reason as a plain, short observation (\"the light turns red — everyone stops\")",
            _ => "your health going down, how many enemies you can see, how far away they are, a big hit landing, reloading or running out of ammo. Say the reason as a plain, short observation (\"taking damage — backing off\")",
        };
        string tactical = mix.Tactical == 0
            ? string.Empty
            : $"""
When you say WHY something happens, the reason MUST come from something {onlyWhat} in the clip: {reasons}.
NEVER invent thoughts, hopes, plans or feelings you cannot see evidence for, and never give exact numbers you cannot count on screen. If you cannot see a reason, describe only the action, or write nothing. Give such a line a low "confidence".

""";

        string chatter = mix.Chattiness switch
        {
            CommentaryChattiness.Quiet => "Write FEW lines: only the 1 or 2 biggest moments of this clip. Long silences are good.",
            CommentaryChattiness.Busy => "Talk often: a line for most actions, with only short gaps (lines never overlap).",
            _ => "Talk the viewer through the video like a friend watching along: a short line at each notable moment (what you are doing, what you see, what you plan next), with natural pauses between lines. Do not chatter non-stop and never repeat yourself.",
        };

        string language2 = mix.AllowSwearing
            ? "Casual swearing is allowed when it fits the moment; never slurs, hate, or attacks on real people."
            : "Keep it clean: no swearing, no profanity, no slurs.";

        string others = otherLines is { Count: > 0 }
            ? "Lines already elsewhere in this video (never repeat their ideas):\n" + string.Join("\n", otherLines.Take(12).Select(t => "- " + t.Replace('\n', ' '))) + "\n"
            : string.Empty;
        string rewrite = string.IsNullOrWhiteSpace(rewriteOf)
            ? string.Empty
            : $"REWRITE: return 1 to 3 different lines for this moment, best first, each able to replace: \"{rewriteOf.Trim()}\". Make each clearly different and better, and follow every rule above.\n{others}";

        string protect = canHearAudio
            ? "Never talk over speech, a conversation or an important sound you hear (a shout, a warning, a door, footsteps, a shot), even a quiet one. Loud steady background noise is fine to talk over."
            : "You cannot hear the clip, so never assume a moment is quiet. Keep lines short and right after the moment they describe.";
        if (!string.IsNullOrWhiteSpace(soundNotes)) protect += " " + soundNotes.Trim();
        string focus = CommentaryEditorial.DescribeFocus(mix, profile);
        if (focus.Length > 0) focus += " ";
        string lineKeys = "\"start\" (number), \"end\" (number), \"text\" (string), \"emphasis\" (array of strings), \"confidence\" (number 0.0 to 1.0), \"event\" (number: when the thing it talks about happens, seconds from the clip start), \"moment\" (string)";
        string returns = canHearAudio
            ? $"Return a JSON object with \"lines\": an array of objects with keys: {lineKeys}; and \"sounds\": an array of {{\"start\", \"end\", \"what\"}} for every stretch of speech or important sound the viewer must hear (seconds from the clip start)."
            : $"Return a JSON array of objects with keys: {lineKeys}.";

        string rule1 = game
            ? "Speak as the player experiencing the moment, not as a passive observer or esports caster."
            : "Speak as a friendly witness describing the moment as it happens, not as a news reporter.";
        string rule5 = game
            ? $"Only narrate what is actually {onlyWhat} on screen (hits, movements, shots, retreats, eliminations). NEVER invent kills or damage not shown."
            : $"Only describe what is actually {onlyWhat} in the video. NEVER invent events, intentions, names or numbers that are not shown.";
        string emphasisExamples = profile switch
        {
            CommentaryProfile.Fortnite => "\"headshot\", \"shockwave\", \"knocked\"",
            CommentaryProfile.Everyday => "\"wow\", \"jump\", \"splash\"",
            _ => "\"headshot\", \"reposition\", \"close\"",
        };

        string prompt = $"""
{intro}
{senses}
{perspective}
{mix.DescribeForPrompt(game)}
{languageLine}
{notes}{storyNotes}{playback}{kills}{tactical}Rules:
1. {rule1}
2. Keep each commentary line SHORT: at most {mix.MaxWordsPerLine} words per line.
3. Keep each line at least {mix.MinReadableSec.ToString("0.0", ci)} seconds long so it can be easily read on screen.
4. Timestamps (start and end) must be in seconds relative to the beginning of this clip (0.0s) and must not go past its end.
5. {rule5}
6. {chatter}
7. {language2}
8. List 1 to 2 key action words in "emphasis" for each line (e.g. {emphasisExamples}).
9. Separate WHEN something happens from WHEN you talk about it. Let the viewer {(canHearAudio ? "see and hear" : "see")} the moment itself, then put the line at the first calm moment just after it (a few seconds at most), and set "event" to the time the thing you talk about happened. A line may explain a move once it has worked, for example during the recovery after an escape, saying what the escape made possible, but only when the clip shows it. If there is no calm moment before the scene changes, leave the line out.
10. {protect}
11. Quiet stretches: after about ten seconds where nothing happens, ONE short observation or joke becomes possible, never required, and the next one needs another quiet stretch. If tension or a story is building, stay silent and let it build. Never invent why {(game ? "you are" : "someone is")} going somewhere; if later footage shows the reason, say it only when the viewer can see it.
12. {focus}Only joke about what is clearly shown; never force a joke.
13. "moment" says what the line reacts to, one of: danger, escape, decision, payoff, mistake, surprise, breather, detail, setup (an earlier move that a later moment explains), observation (a remark in a quiet stretch).
{rewrite}
{returns}
""";
        return forVoice ? prompt + VoiceRules(ci, profile) : prompt;
    }

    private static string VoiceRules(System.Globalization.CultureInfo ci, CommentaryProfile profile) => $"""
Spoken voice: every line will ALSO be read aloud by a voice, exactly as written. So:
- Each line must be easy to say out loud in its time: at most {SpokenWordsPerSecond.ToString("0.0", ci)} words per second, plus {FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.LeadInSec.ToString("0.0", ci)} seconds to start speaking, measured at the speed the finished video plays. A line of 5 words needs {(5 / SpokenWordsPerSecond + FreeVideoStudio.Core.LocalAi.Voice.SpokenWords.LeadInSec).ToString("0.0", ci)} seconds. If the moment is shorter, use fewer words.
- Count words as they are SAID: numbers, abbreviations spelled letter by letter (each letter counts) and repeated words all count.
- Use punctuation to show how to say it: commas for short breaths, "!" for excitement, "?" for questions, and "…" or "—" ONLY where the speaker should clearly stop for a moment (each one adds a short pause). No emojis, hashtags or symbols that cannot be spoken.
- If the meaning depends on stressing a small word (for example "I didn't say HE took it"), write it in normal case and put that word in "emphasis"; the voice stresses small words listed there.
- For every name, {(CommentaryProfiles.IsGame(profile) ? "game term, weapon, " : "")}place, slang word or abbreviation in the line that a voice might say wrongly, add an entry to "pron": "word" (exactly as written in "text") and "ipa" (American English IPA with stress marks, e.g. {(profile == CommentaryProfile.Fortnite ? "\"fˈɔɹtnaɪt\"" : "\"tˈoʊkioʊ\"")}). Leave "pron" empty when every word is ordinary English.
""";
}
