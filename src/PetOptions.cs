using System;
using System.IO;
using System.Text.Json;

partial class VapePet
{
    sealed class PetOptions
    {
        public float Frost { get; set; } = -10;
        public float Cold { get; set; } = 5;
        public float Cool { get; set; } = 15;
        public float Hot { get; set; } = 25;
        public int EventMinMinutes { get; set; } = 3;
        public int EventMaxMinutes { get; set; } = 7;
        public int PhraseMinMinutes { get; set; } = 2;
        public int PhraseMaxMinutes { get; set; } = 4;
        public int HighCpuPercent { get; set; } = 85;
        public int LowBatteryPercent { get; set; } = 15;
        public int ReminderMinutes { get; set; } = 60;
        public int Talkativeness { get; set; } = 50;
        public string Birthday { get; set; } = "";
        public bool MusicLife { get; set; } = true;
        public bool MusicOutfit { get; set; } = true;
        public int MusicStyle { get; set; } = 0; // 0 automatic, 1..8 manual
        public int MusicIntensity { get; set; } = 1;
        public bool MusicAudio { get; set; }
        public int MusicSensitivity { get; set; } = 1;
        public bool WeatherReactions { get; set; } = true;
        public bool Phrases { get; set; } = true;
        public bool Reminders { get; set; }
        public string[] DisabledPhraseCategories { get; set; } = Array.Empty<string>();
    }

    readonly PetOptions petOptions = LoadPetOptions();
    static string PetOptionsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VapePet_life.json");
    static PetOptions LoadPetOptions()
    {
        try { return JsonSerializer.Deserialize<PetOptions>(File.ReadAllText(PetOptionsPath)) ?? new PetOptions(); }
        catch { return new PetOptions(); }
    }

    void SavePetOptions()
    {
        try { File.WriteAllText(PetOptionsPath, JsonSerializer.Serialize(petOptions, new JsonSerializerOptions { WriteIndented = true })); }
        catch (IOException) { }
    }
}
