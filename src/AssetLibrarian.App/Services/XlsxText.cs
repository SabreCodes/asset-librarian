using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace AssetLibrarian.App.Services;

/// <summary>Reads the first sheet of an .xlsx as tab-separated text, for previewing material lists and track lists.</summary>
public static class XlsxText
{
    public static string Read(string path, int maxRows = 400)
    {
        using var zip = ZipFile.OpenRead(path);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var shared = new List<string>();
        var ss = zip.GetEntry("xl/sharedStrings.xml");
        if (ss != null)
        {
            using var s = ss.Open();
            shared = XDocument.Load(s).Descendants(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToList();
        }
        var sheet = zip.GetEntry("xl/worksheets/sheet1.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/sheet"));
        if (sheet == null) return "(no sheets)";
        using var st = sheet.Open();
        var doc = XDocument.Load(st);
        var sb = new StringBuilder();
        int rows = 0;
        foreach (var row in doc.Descendants(ns + "row"))
        {
            if (++rows > maxRows) { sb.AppendLine("..."); break; }
            var cells = row.Elements(ns + "c").Select(c =>
            {
                var v = c.Element(ns + "v")?.Value ?? string.Concat(c.Descendants(ns + "t").Select(t => t.Value));
                return (string?)c.Attribute("t") == "s" && int.TryParse(v, out var i) && i < shared.Count ? shared[i] : v;
            });
            sb.AppendLine(string.Join('\t', cells));
        }
        return sb.ToString();
    }
}
