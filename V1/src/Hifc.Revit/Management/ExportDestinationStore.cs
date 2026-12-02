using System;
using System.IO;
using System.Web.Script.Serialization;

namespace Hifc.Revit.Management
{
    internal sealed class ExportDestination
    {
        public string ProjectName { get; set; }
        public string BuildingName { get; set; }
        public string DirectoryPath { get; set; }
    }

    internal sealed class ExportDestinationStore
    {
        private readonly string path;

        internal ExportDestinationStore(string directory, string modelKey, string kind)
        {
            // ModelReader.Key is a hash of the document identity. Separate files
            // let each export kind keep its destination independently.
            path = Path.Combine(directory, modelKey + (kind == "总图" ? ".site.json" : ".building.json"));
        }

        internal ExportDestination Load()
        {
            return File.Exists(path)
                ? new JavaScriptSerializer().Deserialize<ExportDestination>(File.ReadAllText(path))
                : null;
        }

        internal void Save(ExportDestination destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(destination));
                if (!File.Exists(path))
                {
                    try { File.Move(temporary, path); return; }
                    catch (IOException) when (File.Exists(path)) { }
                }
                ManagementStateStore.ReplaceWithRetry(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal static bool IsStorageError(Exception error) => error is IOException || error is UnauthorizedAccessException
            || error is ArgumentException || error is InvalidOperationException || error is NotSupportedException
            || error is System.Security.SecurityException;
    }
}
