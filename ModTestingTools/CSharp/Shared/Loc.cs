#nullable enable
using Barotrauma;

namespace ModTestingTools
{
    /// <summary>
    /// Panel texts in English and Russian, picked by the game's language setting. Kept in code (not in a Texts/*.xml
    /// content file) so the package stays a single client-only plugin.
    /// </summary>
    internal static class Loc
    {
        private static readonly LanguageIdentifier Russian = "Russian".ToLanguageIdentifier();

        public static bool IsRussian => GameSettings.CurrentConfig.Language == Russian;

        public static string T(string english, string russian) => IsRussian ? russian : english;
    }
}
