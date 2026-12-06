using System.IO.Compression;
using System.Text.Json;

namespace LaciSynchroni.Interop;

/// <summary>
/// Works out how tall a synced character is from the data we already receive:
/// Glamourer state (clan, gender, height slider), Penumbra meta manipulations (RSP height overrides)
/// and the Customize+ profile (root bone Y scale).
/// RSP/cm tables ported from PlayerSync's RspData/HeightConversion (MIT, github.com/universalconquistador/MareSynchronosClient).
/// </summary>
public static class CharacterHeight
{
    public sealed record Measurement(float Cm, float PercentOfVanillaMax);

    // Per clan, index = Glamourer clan id 1..16: vanilla RSP height scale (min, max) and cm per RSP unit, per gender.
    private static readonly (float MaleMin, float MaleMax, float FemaleMin, float FemaleMax, float MaleCm, float FemaleCm)[] Clans =
    [
        default,                                                  // 0 unknown
        (0.960f, 1.040f, 0.960f, 1.040f, 174.8692f, 163.8788f), // Midlander
        (1.056f, 1.144f, 1.056f, 1.144f, 174.9580f, 163.8566f), // Highlander
        (0.961f, 1.039f, 0.961f, 1.039f, 201.9288f, 190.9278f), // Wildwood
        (0.961f, 1.039f, 0.961f, 1.039f, 201.9288f, 190.9278f), // Duskwight
        (0.945f, 1.055f, 0.945f, 1.055f, 91.96967f, 91.96967f), // Plainsfolk
        (0.945f, 1.055f, 0.945f, 1.055f, 91.96967f, 91.96967f), // Dunesfolk
        (0.910f, 0.990f, 0.960f, 1.040f, 174.9778f, 155.8192f), // Seeker of the Sun
        (0.910f, 0.990f, 0.960f, 1.040f, 174.9778f, 155.8192f), // Keeper of the Moon
        (0.962f, 1.038f, 1.000f, 1.160f, 221.9441f, 192.0328f), // Sea Wolf
        (0.962f, 1.038f, 1.000f, 1.160f, 221.9441f, 192.0328f), // Hellsguard
        (1.160f, 1.240f, 0.930f, 1.010f, 174.9323f, 156.9267f), // Raen
        (1.160f, 1.240f, 0.930f, 1.010f, 174.9323f, 156.9267f), // Xaela
        (0.892f, 0.968f, 0.986f, 1.066f, 219.8884f, 187.0450f), // Helion
        (0.892f, 0.968f, 0.986f, 1.066f, 219.8884f, 187.0450f), // The Lost
        (0.984f, 1.066f, 1.111f, 1.189f, 174.8931f, 160.8595f), // Rava
        (0.984f, 1.066f, 1.111f, 1.189f, 174.8931f, 160.8595f), // Veena
    ];

    /// <summary>
    /// The character's height in cm, and as a percentage of the tallest height the game allows for that clan and gender
    /// (100 = max vanilla slider). Null when it can't be worked out; callers must then do nothing.
    /// </summary>
    public static Measurement? Measure(string glamourerBase64, string manipulationBase64, string customizePlusBase64)
    {
        if (string.IsNullOrEmpty(glamourerBase64)) return null;
        if (!TryReadCustomize(glamourerBase64, out int clan, out int gender, out int slider)) return null;
        if (clan < 1 || clan >= Clans.Length || gender is not (0 or 1)) return null;

        var c = Clans[clan];
        float min = gender == 0 ? c.MaleMin : c.FemaleMin;
        float vanillaMax = gender == 0 ? c.MaleMax : c.FemaleMax;
        float max = vanillaMax;
        if (!string.IsNullOrEmpty(manipulationBase64) && !TryReadRspOverrides(manipulationBase64, clan, gender, ref min, ref max)) return null;
        float scale = 1f;
        if (!string.IsNullOrEmpty(customizePlusBase64) && !TryReadCustomizePlusRootScale(customizePlusBase64, out scale)) return null;

        float rsp = (min + (max - min) * Math.Clamp(slider, 0, 100) / 100f) * scale;
        if (!float.IsFinite(rsp) || rsp <= 0) return null;
        return new Measurement(rsp * (gender == 0 ? c.MaleCm : c.FemaleCm), rsp / vanillaMax * 100f);
    }

    public static string Format(float cm, bool feet)
    {
        if (!feet) return $"{cm:F0} cm";
        int inches = (int)MathF.Round(cm / 2.54f);
        return $"{inches / 12}'{inches % 12}\"";
    }

    // Customize+ profile JSON (base64, not compressed): Bones.n_root.Scaling.Y scales the whole character. Missing = 1.
    private static bool TryReadCustomizePlusRootScale(string base64, out float scale)
    {
        scale = 1f;
        try
        {
            using var json = JsonDocument.Parse(Convert.FromBase64String(base64));
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("Bones", out var bones) && bones.ValueKind == JsonValueKind.Object
                && bones.TryGetProperty("n_root", out var root) && root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("Scaling", out var scaling) && scaling.ValueKind == JsonValueKind.Object
                && scaling.TryGetProperty("Y", out var y))
                scale = Math.Abs(y.GetSingle());
            return float.IsFinite(scale) && scale > 0;
        }
        catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadCustomize(string base64, out int clan, out int gender, out int slider)
    {
        clan = gender = slider = 0;
        try
        {
            var raw = Convert.FromBase64String(base64);
            // Glamourer state: a version byte, then gzip'd JSON
            int gz = raw.AsSpan().IndexOf([(byte)0x1F, (byte)0x8B, (byte)0x08]);
            using var json = gz < 0 ? JsonDocument.Parse(raw) : JsonDocument.Parse(Gunzip(raw, gz));
            var customize = json.RootElement.GetProperty("Customize");
            clan = customize.GetProperty("Clan").GetProperty("Value").GetInt32();
            gender = customize.GetProperty("Gender").GetProperty("Value").GetInt32();
            slider = customize.GetProperty("Height").GetProperty("Value").GetInt32();
            return true;
        }
        catch (Exception e) when (e is FormatException or JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
        {
            return false;
        }
    }

    // Penumbra meta blob V1: gzip( version 1, "META0001", IMC, EQP, EQDP, EST, RSP sections ). Each section is int32 count + fixed-size records.
    private static bool TryReadRspOverrides(string base64, int clan, int gender, ref float min, ref float max)
    {
        try
        {
            var data = Gunzip(Convert.FromBase64String(base64), 0);
            if (data.Length < 9 || data[0] != 1 || !data.AsSpan(1, 8).SequenceEqual("META0001"u8)) return false;

            int offset = 9;
            foreach (int recordSize in (ReadOnlySpan<int>)[8 + 6, 4 + 8, 6 + 2, 6 + 2]) // IMC, EQP, EQDP, EST
            {
                long count = ReadCount(data, ref offset);
                long end = offset + count * recordSize;
                if (end > data.Length) return false;
                offset = (int)end;
            }

            int rspCount = ReadCount(data, ref offset);
            if (offset + rspCount * 6L > data.Length) return false;
            // RSP attribute ids: 0 male min, 1 male max, 4 female min, 5 female max
            byte minAttr = (byte)(gender == 0 ? 0 : 4), maxAttr = (byte)(minAttr + 1);
            for (int i = 0; i < rspCount; i++, offset += 6)
            {
                if (data[offset] != clan) continue;
                float value = BitConverter.ToSingle(data, offset + 2);
                if (data[offset + 1] == minAttr) min = value;
                else if (data[offset + 1] == maxAttr) max = value;
            }
            return true;
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or ArgumentException)
        {
            return false;
        }
    }

    private static int ReadCount(byte[] data, ref int offset)
    {
        if (offset + 4 > data.Length) throw new InvalidDataException("Truncated meta data");
        int count = BitConverter.ToInt32(data, offset);
        if (count < 0) throw new InvalidDataException("Negative record count");
        offset += 4;
        return count;
    }

    private static byte[] Gunzip(byte[] raw, int start)
    {
        using var gzip = new GZipStream(new MemoryStream(raw, start, raw.Length - start), CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
