namespace FreeVideoStudio.Core.LocalAi.Voice;

internal static class LocalVoicePackFiles
{
    public const bool Released = true;

    public static readonly LocalAiPackFile[] All =
    [
        new("onnxruntime.dll", LocalAiPackManifest.ReleaseBaseUrl + "onnxruntime.dll", 16471584, "95366724919F4E95ECC60010912ED538AD9804B6683FBD0AAD389749102834B9"),
        new("DirectML.dll", LocalAiPackManifest.ReleaseBaseUrl + "DirectML.dll", 18527776, "9C9E6D822561C6C41B90E6994B3E8857CF1D66DBFB1E0C4C799C7C89B4E92DA1"),
        new("kokoro_v1_fp16.onnx", LocalVoicePackManifest.ReleaseBaseUrl + "kokoro_v1_fp16.onnx", 163234671, "4E31DF972E5A011F27676887AE99A80C33B622148585F4AB783F8AF6EEEECFED"),
        new("voice_female.bin", LocalVoicePackManifest.ReleaseBaseUrl + "voice_female.bin", 522240, "D583CCFF3CDCA2F7FAE535CB998AC07E9FCB90F09737B9A41FA2734EC44A8F0B"),
        new("voice_male.bin", LocalVoicePackManifest.ReleaseBaseUrl + "voice_male.bin", 522240, "C27989F741F7EE34D273A39D8A595CC0837D35F5CED9A29B7CC162614616DF43"),
        new("lexicon_us_gold.json", LocalVoicePackManifest.ReleaseBaseUrl + "lexicon_us_gold.json", 3000469, "DC414872A49A28AE6C141463D502FD945F3B2FDE040484FDC47D00CC4612686F"),
        new("lexicon_us_silver.json", LocalVoicePackManifest.ReleaseBaseUrl + "lexicon_us_silver.json", 3099517, "DE8F67BE911BB6C659187B4A65FD966B6A30E56350E0F790D763210B053AC475"),
    ];
}
