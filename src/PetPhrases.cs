using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text.Json;

partial class VapePet
{
    Dictionary<string, string[]> petPhrases;
    string lastPetPhrase;
    long nextPhraseAt;

    Dictionary<string, string[]> ReadPetPhrases()
    {
        using var fallback = Assembly.GetExecutingAssembly().GetManifestResourceStream("VapePet.Phrases");
        var phrases = JsonSerializer.Deserialize<Dictionary<string, string[]>>(fallback);
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "phrases.json");
            var external = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(path));
            foreach (var group in external)
                if (group.Value?.Length > 0) phrases[group.Key] = group.Value;
        }
        catch { }
        return phrases;
    }

    bool PetPhrase(string category, string value = null)
    {
        long now = Environment.TickCount64;
        if (!petOptions.Phrases || fsHidden || now < nextPhraseAt || me.Hidden ||
            Array.IndexOf(petOptions.DisabledPhraseCategories ?? Array.Empty<string>(), category) >= 0) return false;
        petPhrases ??= ReadPetPhrases();
        if (value == null)
        {
            if (!petPhrases.TryGetValue(category, out var group)) return false;
            var choices = Array.FindAll(group, text => !string.IsNullOrWhiteSpace(text) && text != lastPetPhrase);
            if (choices.Length == 0) return false;
            value = choices[rnd.Next(choices.Length)];
        }
        if (value == lastPetPhrase) return false;
        var cursor = PointToClient(System.Windows.Forms.Cursor.Position);
        float x = me.X, y = CatTop(me) - U(2);
        if (Math.Abs(cursor.X - x) < U(22) && Math.Abs(cursor.Y - y) < U(18)) return false;
        lastPetPhrase = value;
        int min = Math.Clamp(petOptions.PhraseMinMinutes, 1, 120);
        int max = Math.Clamp(petOptions.PhraseMaxMinutes, min, 120);
        double talk = Math.Clamp(petOptions.Talkativeness, 0, 100) / 100d;
        nextPhraseAt = now + (long)((min + (max - min) * (1 - talk)) * 60000);
        Say(value, x, y, 'K');
        return true;
    }

    string WeatherPhraseCategory()
    {
        if (forceNight == 1 || (forceNight < 0 && WxActive && !wxIsDay)) return "night";
        if (!WxActive) return "time";
        if (IsStorm) return "storm";
        if (IsRain) return "rain";
        if (IsSnow) return "snow";
        if (IsFog) return "fog";
        if (wxWind >= 8) return "wind";
        if (wxTemp > petOptions.Hot) return "heat";
        if (wxTemp < petOptions.Cold) return "cold";
        return "sun";
    }
}
