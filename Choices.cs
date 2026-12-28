using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DisplaySwitcher
{
    // Which buttons to show, per monitor name and kind (zoom, resolution, refresh).
    // One tab-separated line each: monitor, kind, comma-separated values. No line means defaults.
    public class Choices
    {
        readonly string file;
        readonly Dictionary<string, List<string>> map = new Dictionary<string, List<string>>();

        public Choices(string file)
        {
            this.file = file;
            if (!File.Exists(file)) return;
            foreach (var p in File.ReadAllLines(file).Select(l => l.Split('\t')).Where(p => p.Length == 3))
                map[p[0] + "\t" + p[1]] = p[2].Split(',').Where(v => v != "").ToList();
        }

        public List<string> Get(string monitor, string kind)
        {
            List<string> v;
            return map.TryGetValue(monitor + "\t" + kind, out v) ? v : null;
        }

        public void Set(string monitor, string kind, List<string> values) { map[monitor + "\t" + kind] = values; }
        public void Clear() { map.Clear(); }
        public void Save() { File.WriteAllLines(file, map.Select(kv => kv.Key + "\t" + string.Join(",", kv.Value))); }
    }
}
