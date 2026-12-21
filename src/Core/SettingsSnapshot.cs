using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace TweakBench.Core
{
    /// <summary>A portable comparison, not a profile or a restore point. Only catalog IDs
    /// and their states can leave the reader. Never serialize a TweakStatus or an exception.</summary>
    public static class SettingsSnapshot
    {
        public static string Capture(Func<Tweak, TweakStatus> read)
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
            var text = new StringBuilder("Tweak Bench snapshot v1\n");
            var items = Catalog.All;
            foreach (var item in items)
            {
                var state = TweakState.Unknown;
                try
                {
                    var value = read(item);
                    if (value != null && Enum.IsDefined(typeof(TweakState), value.State))
                        state = value.State;
                }
                catch (Exception) { /* Keep failures visible as Unknown without including identifying details. */ }
                text.Append(item.Id).Append('\t').Append(state).Append('\n');
            }
            return text.Append("End\t").Append(items.Count.ToString(CultureInfo.InvariantCulture)).Append('\n').ToString();
        }

        // Losing the "before" file on a second capture would defeat the comparison.
        public static void SaveNew(string path, Func<Tweak, TweakStatus> read)
        {
            if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose a new .txt file.");
            string text = Capture(read);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
                writer.Write(text);
        }
    }
}
