using System.IO;
using TXTextControl;
using TXTextControl.DocumentServer.Fields;

namespace WpfInvoiceGenerator;
public static partial class InvoiceDocuments
{
    public static void ValidateTemplate(byte[] template)
    {
        using var tx = new ServerTextControl();
        tx.Create();
        tx.Load(template, BinaryStreamType.WordprocessingML, new LoadSettings { ApplicationFieldFormat = ApplicationFieldFormat.MSWord, LoadSubTextParts = true });
        var names = tx.ApplicationFields.Cast<ApplicationField>().Select(f => new MergeField(f).Name).ToHashSet(StringComparer.Ordinal);
        var required = new[]
        {
            "Number",
            "InvoiceDate",
            "Customer",
            "Address",
            "Subtotal",
            "Tax",
            "Total",
            "Description",
            "Quantity",
            "UnitPrice",
            "LineTotal"
        };
        string[] missing = required.Where(name => !names.Contains(name)).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("Template fields missing: " + string.Join(", ", missing));
    }
}
