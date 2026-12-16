using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Orofoods.Web.Integrations.Erp.Wmc;
using Orofoods.Web.ViewModels.Finance;

namespace Orofoods.Web.Services.Payments;

public interface IPointReceivablesReportExporter
{
    byte[] ToExcel(PointReceivablesReport report);
    byte[] ToPdf(PointReceivablesReport report);
}

/// <summary>Exports only the fields approved for the Point receivables report.</summary>
public sealed class PointReceivablesReportExporter : IPointReceivablesReportExporter
{
    private static readonly string[] Headers =
    [
        "ID pagamento", "ID order Mercado Pago", "ID pedido Orofoods", "ID tentativa Orofoods", "Data/hora",
        "Terminal físico", "POS", "Loja", "Origem", "Modalidade", "Valor bruto", "Taxas",
        "Valor líquido", "Estornado", "Status", "Resultado associação", "Motorista", "Romaneio", "NF sugerida"
    ];
    private static readonly string[] WmcHeaders =
    [
        "Romaneio", "Data romaneio", "Motorista WMC", "Pedido", "Venda", "Número NF", "Código cliente",
        "Data faturamento", "Valor NF", "CODCPAGTO", "Condição de pagamento", "STATUS_NFE", "DATACANCELAMENTO",
        "Associação"
    ];

    public byte[] ToExcel(PointReceivablesReport report)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXml(archive, "[Content_Types].xml", writer =>
            {
                writer.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
                writer.WriteStartElement("Default"); writer.WriteAttributeString("Extension", "rels"); writer.WriteAttributeString("ContentType", "application/vnd.openxmlformats-package.relationships+xml"); writer.WriteEndElement();
                writer.WriteStartElement("Default"); writer.WriteAttributeString("Extension", "xml"); writer.WriteAttributeString("ContentType", "application/xml"); writer.WriteEndElement();
                writer.WriteStartElement("Override"); writer.WriteAttributeString("PartName", "/xl/workbook.xml"); writer.WriteAttributeString("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"); writer.WriteEndElement();
                writer.WriteStartElement("Override"); writer.WriteAttributeString("PartName", "/xl/worksheets/sheet1.xml"); writer.WriteAttributeString("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"); writer.WriteEndElement();
                writer.WriteEndElement();
            });
            WriteXml(archive, "_rels/.rels", writer =>
            {
                writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                writer.WriteStartElement("Relationship"); writer.WriteAttributeString("Id", "rId1"); writer.WriteAttributeString("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"); writer.WriteAttributeString("Target", "xl/workbook.xml"); writer.WriteEndElement();
                writer.WriteEndElement();
            });
            WriteXml(archive, "xl/workbook.xml", writer =>
            {
                writer.WriteStartElement("workbook", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
                writer.WriteAttributeString("xmlns", "r", null, "http://schemas.openxmlformats.org/officeDocument/2006/relationships");
                writer.WriteStartElement("sheets"); writer.WriteStartElement("sheet");
                writer.WriteAttributeString("name", "Recebimentos Point"); writer.WriteAttributeString("sheetId", "1"); writer.WriteAttributeString("r", "id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships", "rId1");
                writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
            });
            WriteXml(archive, "xl/_rels/workbook.xml.rels", writer =>
            {
                writer.WriteStartElement("Relationships", "http://schemas.openxmlformats.org/package/2006/relationships");
                writer.WriteStartElement("Relationship"); writer.WriteAttributeString("Id", "rId1"); writer.WriteAttributeString("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"); writer.WriteAttributeString("Target", "worksheets/sheet1.xml"); writer.WriteEndElement();
                writer.WriteEndElement();
            });
            WriteXml(archive, "xl/worksheets/sheet1.xml", writer => WriteWorksheet(writer, report));
        }
        return output.ToArray();
    }

    public byte[] ToPdf(PointReceivablesReport report)
    {
        var lines = new List<string>
        {
            "Relatorio de Recebimentos Mercado Pago Point + WMC",
            $"Periodo de pagamento: {report.DateFrom:dd/MM/yyyy} a {report.DateTo:dd/MM/yyyy} (America/Sao_Paulo)",
            $"Transacoes: {report.Rows.Count} | Bruto: {Money(report.GrossTotal)} | Taxas: {Money(report.FeeTotal)} | Liquido informado: {Money(report.NetTotal)}",
            "ID pagamento | Data/hora | Terminal/POS | Origem | Status | Bruto / Taxa / Liquido | Associacao"
        };
        lines.AddRange(report.Rows.Select(row =>
            $"{row.PaymentId} | Orofoods {row.OrofoodsOrderId?.ToString(CultureInfo.InvariantCulture) ?? "-"}/{row.OrofoodsPaymentAttemptId?.ToString(CultureInfo.InvariantCulture) ?? "-"} | {row.PaymentDate:dd/MM/yyyy HH:mm:ss} | {row.TerminalLabel}/{row.PosId ?? "-"}/{row.StoreId ?? "-"} | {row.OriginLabel} | {row.Status} | {Money(row.GrossAmount)}/{Money(row.FeeAmount)}/{Money(row.NetAmount)} | {row.AssociationLabel}"));
        lines.Add("");
        lines.Add("NF-e WMC autorizadas por romaneio");
        lines.Add("Romaneio | Data | Motorista WMC | Pedido | Venda | NF | Cliente | Data NF | Valor | Condição | STATUS_NFE | DATACANCELAMENTO | Associação");
        if (report.WmcReadStatus == WmcPointReceivablesReadStatus.Disabled)
            lines.Add("Leitura WMC desativada");
        else if (report.WmcReadStatus == WmcPointReceivablesReadStatus.Unavailable)
            lines.Add("Leitura WMC indisponível nesta consulta");
        else if (report.WmcInvoices.Count == 0)
            lines.Add("Nenhuma NF-e autorizada encontrada");
        else
            lines.AddRange(report.WmcInvoices.Select(invoice =>
                $"{invoice.RomaneioNumber} | {invoice.RomaneioDate:dd/MM/yyyy HH:mm} | {invoice.WmcDriverCode ?? "-"} | {invoice.OrderNumber ?? "-"} | {invoice.SaleNumber ?? "-"} | {invoice.InvoiceNumber ?? "-"} | {invoice.CustomerCode ?? "-"} | {invoice.InvoiceDate?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? "-"} | {Money(invoice.GrossAmount)} | {invoice.PaymentConditionCode ?? "-"} {invoice.PaymentConditionDescription ?? ""} | {invoice.NfeStatus} | {invoice.CancellationDate?.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) ?? "-"} | Associação desativada"));

        var asciiLines = lines.Select(ToPdfSafeText).ToArray();
        const int linesPerPage = 40;
        var pageGroups = asciiLines.Chunk(linesPerPage).ToArray();
        if (pageGroups.Length == 0)
            pageGroups = [Array.Empty<string>()];

        var objects = new List<byte[]>
        {
            Encoding.Latin1.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            Array.Empty<byte>(), // Pages tree, populated after page objects are known.
            Encoding.Latin1.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
        };
        var pageObjectIds = new List<int>();

        foreach (var group in pageGroups)
        {
            var content = BuildContent(group);
            var contentObjectId = objects.Count + 1;
            objects.Add(Encoding.Latin1.GetBytes($"<< /Length {content.Length} >>\nstream\n").Concat(content).Concat(Encoding.Latin1.GetBytes("\nendstream")).ToArray());
            var pageObjectId = objects.Count + 1;
            objects.Add(Encoding.Latin1.GetBytes($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentObjectId} 0 R >>"));
            pageObjectIds.Add(pageObjectId);
        }
        objects[1] = Encoding.Latin1.GetBytes($"<< /Type /Pages /Kids [{string.Join(" ", pageObjectIds.Select(id => $"{id} 0 R"))}] /Count {pageObjectIds.Count} >>");

        using var output = new MemoryStream();
        WriteAscii(output, "%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(output.Position);
            WriteAscii(output, $"{index + 1} 0 obj\n");
            output.Write(objects[index]);
            WriteAscii(output, "\nendobj\n");
        }

        var xrefOffset = output.Position;
        WriteAscii(output, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            WriteAscii(output, $"{offset:0000000000} 00000 n \n");
        WriteAscii(output, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefOffset}\n%%EOF");
        return output.ToArray();
    }

    private static void WriteWorksheet(XmlWriter writer, PointReceivablesReport report)
    {
        writer.WriteStartElement("worksheet", "http://schemas.openxmlformats.org/spreadsheetml/2006/main");
        writer.WriteStartElement("sheetData");
        WriteTextRow(writer, 1, ["Relatório de Recebimentos Mercado Pago Point + WMC"]);
        WriteTextRow(writer, 2, [$"Período de pagamento: {report.DateFrom:dd/MM/yyyy} a {report.DateTo:dd/MM/yyyy} (America/Sao_Paulo)"]);
        WriteTextRow(writer, 3, [$"Transações: {report.Rows.Count}", "Valor bruto", report.GrossTotal.ToString(CultureInfo.InvariantCulture), "Taxas", report.FeeTotal.ToString(CultureInfo.InvariantCulture), "Valor líquido", report.NetTotal.ToString(CultureInfo.InvariantCulture)]);
        WriteTextRow(writer, 4, Headers);
        var rowNumber = 5;
        foreach (var row in report.Rows)
        {
            var values = new object?[]
            {
                row.PaymentId, row.MercadoPagoOrderId, row.OrofoodsOrderId?.ToString(CultureInfo.InvariantCulture),
                row.OrofoodsPaymentAttemptId?.ToString(CultureInfo.InvariantCulture),
                row.PaymentDate.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), row.TerminalLabel, row.PosId, row.StoreId,
                row.OriginLabel, row.ModalityLabel, row.GrossAmount, row.FeeAmount, row.NetAmount, row.RefundedAmount,
                row.Status, row.AssociationLabel, row.DriverName, row.RomaneioNumber, row.SuggestedInvoiceId
            };
            WriteRow(writer, rowNumber++, values);
        }
        rowNumber++;
        WriteTextRow(writer, rowNumber++, ["NF-e autorizadas no WMC · filtro por data do romaneio · condição da nota não identifica o pagamento recebido"]);
        if (report.WmcReadStatus == WmcPointReceivablesReadStatus.Disabled)
        {
            WriteTextRow(writer, rowNumber++, ["Leitura WMC desativada"]);
        }
        else if (report.WmcReadStatus == WmcPointReceivablesReadStatus.Unavailable)
        {
            WriteTextRow(writer, rowNumber++, ["Leitura WMC indisponível nesta consulta"]);
        }
        else
        {
            WriteTextRow(writer, rowNumber++, WmcHeaders);
            foreach (var invoice in report.WmcInvoices)
            {
                var values = new object?[]
                {
                    invoice.RomaneioNumber,
                    invoice.RomaneioDate.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    invoice.WmcDriverCode,
                    invoice.OrderNumber,
                    invoice.SaleNumber,
                    invoice.InvoiceNumber,
                    invoice.CustomerCode,
                    invoice.InvoiceDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    invoice.GrossAmount,
                    invoice.PaymentConditionCode,
                    invoice.PaymentConditionDescription,
                    invoice.NfeStatus,
                    invoice.CancellationDate?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    "Associação desativada"
                };
                WriteRow(writer, rowNumber++, values);
            }
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteTextRow(XmlWriter writer, int rowNumber, IReadOnlyList<string> values) =>
        WriteRow(writer, rowNumber, values.Cast<object?>().ToArray());

    private static void WriteRow(XmlWriter writer, int rowNumber, IReadOnlyList<object?> values)
    {
        writer.WriteStartElement("row"); writer.WriteAttributeString("r", rowNumber.ToString(CultureInfo.InvariantCulture));
        for (var column = 0; column < values.Count; column++)
        {
            var value = values[column];
            writer.WriteStartElement("c"); writer.WriteAttributeString("r", $"{ColumnName(column + 1)}{rowNumber}");
            if (value is decimal number)
            {
                writer.WriteAttributeString("t", "n"); writer.WriteElementString("v", number.ToString(CultureInfo.InvariantCulture));
            }
            else if (value is not null)
            {
                writer.WriteAttributeString("t", "inlineStr"); writer.WriteStartElement("is"); writer.WriteStartElement("t");
                writer.WriteAttributeString("xml", "space", null, "preserve"); writer.WriteString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                writer.WriteEndElement(); writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    private static void WriteXml(ZipArchive archive, string path, Action<XmlWriter> write)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
        write(writer);
    }

    private static string ColumnName(int column)
    {
        var name = "";
        while (column > 0)
        {
            column--;
            name = (char)('A' + column % 26) + name;
            column /= 26;
        }
        return name;
    }

    private static byte[] BuildContent(IReadOnlyList<string> lines)
    {
        var content = new StringBuilder("BT\n/F1 8 Tf\n36 560 Td\n12 TL\n");
        foreach (var line in lines)
        {
            var safe = ToPdfSafeText(line);
            if (safe.Length > 132)
                safe = safe[..129] + "...";
            content.Append('(').Append(safe.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)).Append(") Tj\nT*\n");
        }
        content.Append("ET");
        return Encoding.Latin1.GetBytes(content.ToString());
    }

    private static string ToPdfSafeText(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            builder.Append(character is >= ' ' and <= '~' ? character : '?');
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("pt-BR"));
    private static string Money(decimal? value) => value?.ToString("N2", CultureInfo.GetCultureInfo("pt-BR")) ?? "N/I";
    private static void WriteAscii(Stream stream, string value) => stream.Write(Encoding.Latin1.GetBytes(value));
}
