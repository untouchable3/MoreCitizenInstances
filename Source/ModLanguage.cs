using ColossalFramework;

namespace MoreCitizenInstances
{
    internal static class ModLanguage
    {
        private const string SettingsFileName = "MoreCitizenInstances";
        private static SavedInt preference;
        private static volatile int selected;

        internal static int Selected { get { return selected; } }

        internal static void Load()
        {
            if (preference != null) return;
            if (GameSettings.FindSettingsFileByName(SettingsFileName) == null)
                GameSettings.AddSettingsFile(new SettingsFile { fileName = SettingsFileName });
            preference = new SavedInt("Language", SettingsFileName, 0, true);
            selected = Normalize(preference.value);
        }

        internal static bool Select(int value)
        {
            int next = Normalize(value);
            if (selected == next) return false;
            preference.value = next;
            selected = next;
            return true;
        }

        internal static string Text(string chinese, string english)
        {
            return selected == 1 ? english : chinese;
        }

        private static int Normalize(int value) { return value == 1 ? 1 : 0; }
    }
}
