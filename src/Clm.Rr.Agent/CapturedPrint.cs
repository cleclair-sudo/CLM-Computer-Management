using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Clm.Rr.Agent;

internal sealed record CapturedPrint(Guid Id, DateTime SubmittedUtc, string User, string Document, byte[] Xps)
{
    public static CapturedPrint Read(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length is < 1053 or > 134218780)
        {
            throw new InvalidDataException("The captured print job has an invalid size.");
        }
        using var reader = new BinaryReader(input, Encoding.Unicode);
        if (reader.ReadUInt32() != 0x314D4C43)
        {
            throw new InvalidDataException("The captured print job has an invalid header.");
        }
        var id = new Guid(reader.ReadBytes(16));
        var submitted = DateTime.FromFileTimeUtc(reader.ReadInt64());
        var user = Encoding.Unicode.GetString(reader.ReadBytes(512)).TrimEnd('\0');
        var document = Encoding.Unicode.GetString(reader.ReadBytes(512)).TrimEnd('\0');
        var data = reader.ReadBytes(checked((int)(input.Length - input.Position)));
        return new CapturedPrint(id, submitted, user, document, data);
    }

    public (int Pages, string Duplex) Layout()
    {
        using var input = new MemoryStream(Xps, false);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count > 50000 || archive.Entries.Sum(item => item.Length) > 512L * 1024 * 1024)
        {
            throw new InvalidDataException("The print document is too large to process.");
        }

        var entries = archive.Entries.ToDictionary(item => "/" + item.FullName, StringComparer.Ordinal);
        var root = ReadXml(entries, "/_rels/.rels");
        var starts = root.Root?.Elements().Where(item => (string?)item.Attribute("Type")
            == "http://schemas.microsoft.com/xps/2005/06/fixedrepresentation").ToArray() ?? [];
        if (starts.Length != 1)
        {
            throw new InvalidDataException("Use legacy XPS output in the CLM queue. Other print formats are not supported.");
        }

        var sequencePath = Resolve("/", (string?)starts[0].Attribute("Target"));
        var sequence = ReadXml(entries, sequencePath);
        XNamespace xps = "http://schemas.microsoft.com/xps/2005/06";
        if (sequence.Root?.Name != xps + "FixedDocumentSequence")
        {
            throw new InvalidDataException("The print document has an invalid page sequence.");
        }
        var pages = 0;
        foreach (var reference in sequence.Root.Elements(xps + "DocumentReference"))
        {
            var documentPath = Resolve(sequencePath, (string?)reference.Attribute("Source"));
            var document = ReadXml(entries, documentPath);
            if (document.Root?.Name != xps + "FixedDocument")
            {
                throw new InvalidDataException("The print document has an invalid document reference.");
            }
            foreach (var page in document.Root.Elements(xps + "PageContent"))
            {
                var pagePath = Resolve(documentPath, (string?)page.Attribute("Source"));
                var content = ReadXml(entries, pagePath);
                if (content.Root?.Name != xps + "FixedPage")
                {
                    throw new InvalidDataException("The print document has an invalid page.");
                }
                pages++;
                if (pages > 10000) throw new InvalidDataException("Print at most 10,000 pages per job.");
            }
        }

        var duplex = new HashSet<string>(StringComparer.Ordinal);
        var ticketPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var relationship in entries.Values.Where(item => item.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            var path = "/" + relationship.FullName;
            var source = path == "/_rels/.rels" ? "/" : path.Replace("/_rels/", "/")[..^5];
            foreach (var link in ReadXml(entries, path).Root?.Elements() ?? [])
            {
                if ((string?)link.Attribute("Type") == "http://schemas.microsoft.com/xps/2005/06/printticket")
                {
                    ticketPaths.Add(Resolve(source, (string?)link.Attribute("Target")));
                }
            }
        }
        foreach (var path in ticketPaths)
        {
            var ticket = ReadXml(entries, path);
            foreach (var item in ticket.Descendants().Where(item => item.Attribute("name") is not null))
            {
                var name = ((string)item.Attribute("name")!).Split(':').Last();
                if (name.Contains("Duplex", StringComparison.Ordinal))
                {
                    var option = item.Elements().FirstOrDefault(node => node.Name.LocalName == "Option");
                    var value = ((string?)option?.Attribute("name"))?.Split(':').Last();
                    if (value is not ("OneSided" or "TwoSidedLongEdge" or "TwoSidedShortEdge"))
                        throw new InvalidDataException("The duplex print setting is unsupported.");
                    duplex.Add(value);
                }
                if (name.Contains("Copies", StringComparison.Ordinal))
                {
                    var value = item.Descendants().FirstOrDefault(node => node.Name.LocalName == "Value")?.Value;
                    if (value != "1")
                    {
                        throw new InvalidDataException("Use one copy and one page per sheet. Submit additional copies as separate jobs.");
                    }
                }
                if (name.Contains("NUp", StringComparison.Ordinal))
                {
                    var option = item.Elements().FirstOrDefault(node => node.Name.LocalName == "Option");
                    if (option is not null && option.Descendants().Where(node => node.Name.LocalName == "Value")
                        .Any(node => node.Value != "1"))
                        throw new InvalidDataException("Use one page per sheet in the CLM queue.");
                }
            }
        }
        if (duplex.Count > 1)
            throw new InvalidDataException("Mixed duplex settings are not supported. Submit separate jobs.");
        if (pages == 0) throw new InvalidDataException("The print document has no pages.");
        return (pages, duplex.SingleOrDefault() ?? "OneSided");
    }

    private static XDocument ReadXml(Dictionary<string, ZipArchiveEntry> entries, string path)
    {
        if (!entries.TryGetValue(path, out var entry) || entry.Length > 32 * 1024 * 1024)
        {
            throw new InvalidDataException("The print document contains an invalid part.");
        }
        using var input = entry.Open();
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 32 * 1024 * 1024
        });
        return XDocument.Load(reader);
    }

    private static string Resolve(string source, string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Contains('\\'))
        {
            throw new InvalidDataException("The print document contains an invalid reference.");
        }
        var origin = new Uri("https://clm.invalid" + source);
        var resolved = new Uri(origin, target);
        if (resolved.Host != "clm.invalid" || resolved.Scheme != "https"
            || resolved.Query.Length != 0 || resolved.Fragment.Length != 0)
        {
            throw new InvalidDataException("The print document contains an external reference.");
        }
        return Uri.UnescapeDataString(resolved.AbsolutePath);
    }
}
