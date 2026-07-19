using System.Globalization;
using Autodesk.Revit.DB;

namespace Pulse.Revit.Services
{
    internal static class RevitDocumentIdentity
    {
        public static string From(Document document)
        {
            if (document == null)
                return string.Empty;

            return document.GetHashCode().ToString(CultureInfo.InvariantCulture)
                + "|" + (document.PathName ?? string.Empty)
                + "|" + (document.Title ?? string.Empty);
        }
    }
}
