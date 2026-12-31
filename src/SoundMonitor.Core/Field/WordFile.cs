using System.IO.Compression;
using System.Security;
using System.Text;

namespace SoundMonitor.Core.Field;

/// <summary>A simple Word document: headings, paragraphs, lists and tables. It needs no other library.</summary>
public sealed class WordFile
{
    const string Ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    const int WidthTw = 9638; // A4 with 2 cm margins
    readonly StringBuilder _b = new();

    public WordFile Title(string t) => Par(t, "Title");
    public WordFile Heading(string t) => Par(t, "Heading1");
    public WordFile Text(string t) => Par(t, null);
    /// <summary>Text that stays on the same page as what follows it.</summary>
    public WordFile Lead(string t) => Par(t, "Lead");
    public WordFile Note(string t) => Par(t, "Note");

    /// <param name="shares">Relative widths of the columns.</param>
    public WordFile Table(int[] shares, string[] head, IEnumerable<string[]> rows)
    {
        var w = shares.Select(s => WidthTw * s / shares.Sum()).ToArray();
        _b.Append("<w:tbl><w:tblPr><w:tblW w:w=\"").Append(w.Sum()).Append("\" w:type=\"dxa\"/><w:tblBorders>");
        foreach (var s in new[] { "top", "bottom", "insideH" }) _b.Append($"<w:{s} w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"B8C4BD\"/>");
        _b.Append("</w:tblBorders><w:tblLayout w:type=\"fixed\"/><w:tblCellMar><w:top w:w=\"50\" w:type=\"dxa\"/><w:left w:w=\"80\" w:type=\"dxa\"/><w:bottom w:w=\"50\" w:type=\"dxa\"/><w:right w:w=\"80\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid>");
        foreach (var x in w) _b.Append($"<w:gridCol w:w=\"{x}\"/>");
        _b.Append("</w:tblGrid>");
        Row(head, w, true);
        foreach (var r in rows) Row(r, w, false);
        _b.Append("</w:tbl>");
        return Par("", "Cell");
    }

    void Row(string[] cells, int[] w, bool head)
    {
        _b.Append("<w:tr><w:trPr><w:cantSplit/>").Append(head ? "<w:tblHeader/>" : "").Append("</w:trPr>");
        for (var i = 0; i < w.Length; i++)
        {
            _b.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{w[i]}\" w:type=\"dxa\"/>{(head ? "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"E3ECE6\"/>" : "")}</w:tcPr>");
            Par(cells[i], head ? "CellHead" : "Cell");
            _b.Append("</w:tc>");
        }
        _b.Append("</w:tr>");
    }

    WordFile Par(string t, string? style)
    {
        // characters that XML does not allow would make the document unreadable
        var clean = SecurityElement.Escape(new string([.. t.Where(c => c >= ' ' || c == '\t')]));
        _b.Append("<w:p>").Append(style is null ? "" : $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>").Append($"<w:r><w:t xml:space=\"preserve\">{clean}</w:t></w:r></w:p>");
        return this;
    }

    /// <summary>The old file stays whole if writing fails.</summary>
    public void Save(string path)
    {
        var tmp = path + ".new";
        using (var z = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
        {
            Put(z, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/><Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/></Types>");
            Put(z, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Put(z, "word/_rels/document.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Put(z, "word/styles.xml", $"<w:styles {Ns}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:cs=\"Calibri\"/><w:sz w:val=\"22\"/><w:lang w:val=\"en-GB\"/></w:rPr></w:rPrDefault></w:docDefaults>"
                + "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:pPr><w:spacing w:after=\"120\" w:line=\"271\" w:lineRule=\"auto\"/></w:pPr></w:style>"
                + Style("Title", "Title", "<w:spacing w:after=\"80\"/>", "<w:b/><w:color w:val=\"1F5A40\"/><w:sz w:val=\"40\"/>")
                + Style("Heading1", "heading 1", "<w:keepNext/><w:spacing w:before=\"280\" w:after=\"80\"/><w:outlineLvl w:val=\"0\"/>", "<w:b/><w:color w:val=\"1F5A40\"/><w:sz w:val=\"28\"/>")
                + Style("Lead", "Lead", "<w:keepNext/>", "")
                + Style("Note", "Note", "", "<w:color w:val=\"5A665F\"/><w:sz w:val=\"20\"/>")
                + Style("Cell", "Cell", "<w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", "<w:sz w:val=\"19\"/>")
                + Style("CellHead", "Cell head", "<w:keepNext/><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/>", "<w:b/><w:sz w:val=\"19\"/>") + "</w:styles>");
            Put(z, "word/document.xml", $"<w:document {Ns}><w:body>{_b}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1134\" w:right=\"1134\" w:bottom=\"1134\" w:left=\"1134\" w:header=\"567\" w:footer=\"567\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>");
        }
        File.Move(tmp, path, true);

        static string Style(string id, string name, string p, string r) =>
            $"<w:style w:type=\"paragraph\" w:styleId=\"{id}\"><w:name w:val=\"{name}\"/><w:basedOn w:val=\"Normal\"/><w:qFormat/><w:pPr>{p}</w:pPr><w:rPr>{r}</w:rPr></w:style>";
        static void Put(ZipArchive z, string name, string xml)
        {
            using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
        }
    }
}
