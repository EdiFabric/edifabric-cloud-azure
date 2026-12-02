using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using EdiFabric.Core.Annotations.Edi;
using EdiFabric.Core.Model.Edi;

namespace EdiFabric.Api.DotNet
{
    /// <summary>
    /// The EDI templates, the C# classes of the transactions, that the API reads EDI into and writes EDI from.
    /// They come from three places, in this order:
    /// 1. The templates folder: your class libraries of templates, for example built from the C# templates of the EDI spec library or
    ///    the EDI Spec Builder, one library per version or per trading partner. Every .dll in the folder is loaded at startup.
    /// 2. ediFabric .NET itself, for the 997, 999, TA1 and CONTRL acknowledgments.
    /// 3. The EdiFabric.Templates.* NuGet packages the project references: X12 004010, HIPAA 5010, EDIFACT, HL7 2.6, NCPDP and VDA.
    /// A transaction is matched on its standard, its ID and its version. A template without a version in its [Message] attribute
    /// matches any version, and among those, the one whose namespace ends with the version wins, such as X12004010 for 004010.
    /// The read parameter model, or a Model property in a transaction's JSON, names the assembly to use instead, when it's loaded.
    /// </summary>
    public static class EdiTemplates
    {
        /// <summary>The template packages the projects reference. Remove a package and its standard is simply not available.</summary>
        private static readonly string[] Packages =
        {
            "EdiFabric.Templates.X12",
            "EdiFabric.Templates.Hipaa",
            "EdiFabric.Templates.Edifact",
            "EdiFabric.Templates.Hl7",
            "EdiFabric.Templates.Ncpdp",
            "EdiFabric.Templates.Vda",
        };

        private static List<Template> _templates = new();
        private static readonly ConcurrentDictionary<string, Type?> Cache = new();

        /// <summary>The assemblies in use, for the logs.</summary>
        public static IReadOnlyList<string> Assemblies { get; private set; } = Array.Empty<string>();

        /// <summary>Loads the templates: the .dll files in folder, if there is one, then ediFabric .NET and the template packages.</summary>
        public static void Init(string? folder)
        {
            var assemblies = new List<(Assembly Assembly, int Rank)>();

            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder, "*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        assemblies.Add((AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file)), 0));
                    }
                    catch (Exception ex) when (ex is BadImageFormatException or FileLoadException)
                    {
                        Console.WriteLine($"Skipped '{file}': it isn't a .NET assembly that can be loaded ({ex.Message}).");
                    }
                }
            }

            assemblies.Add((typeof(EdiMessage).Assembly, 1));

            foreach (var package in Packages)
            {
                try
                {
                    assemblies.Add((Assembly.Load(new AssemblyName(package)), 2));
                }
                catch (FileNotFoundException)
                {
                    // The package isn't referenced.
                }
            }

            var templates = new List<Template>();
            foreach (var (assembly, rank) in assemblies.DistinctBy(a => a.Assembly.FullName))
            {
                Type[] types;
                try
                {
                    types = assembly.GetExportedTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
                }

                foreach (var type in types)
                {
                    var attribute = type.GetCustomAttribute<MessageAttribute>();
                    if (attribute != null && typeof(EdiMessage).IsAssignableFrom(type))
                        templates.Add(new Template(type, attribute, rank, assembly.GetName().Name ?? "", FirstSegment(type)));
                }
            }

            _templates = templates;
            Cache.Clear();
            Assemblies = templates.Select(t => t.AssemblyName).Distinct().ToList();
        }

        /// <summary>The template for a transaction, or an InvalidDataException when there is none.</summary>
        /// <param name="format">X12, EDIFACT, HL7, TELCO or VDA.</param>
        /// <param name="id">The transaction ID, such as 850, 837, INVOIC, ADTA01, B1 or 4905.</param>
        /// <param name="version">The version, such as 004010, 005010X222A1, D96A, 26 or D0.</param>
        /// <param name="model">The name of the assembly to use, when it's loaded.</param>
        /// <param name="eancom">Whether the EDIFACT transaction is EANCOM.</param>
        /// <param name="eancomS3">EANCOM syntax 3 instead of 4, for templates that come in both.</param>
        public static Type Find(string format, string? id, string? version, string? model = null, bool eancom = false, bool eancomS3 = false)
        {
            if (string.IsNullOrEmpty(id))
                throw new InvalidDataException($"No {format} transaction ID.");

            var key = string.Join("|", format, id, version, model, eancom, eancomS3);
            var type = Cache.GetOrAdd(key, _ => Match(format, id, version, model, eancom, eancomS3));

            return type ?? throw new InvalidDataException(
                $"No EDI template was found for {format} {id}{(string.IsNullOrEmpty(version) ? "" : " version " + version)}. " +
                "Add the template for it to the templates folder.");
        }

        /// <summary>The VDA template whose first record is recordType, such as 511 for 4905.</summary>
        public static Type? FindVdaByRecord(string recordType, string? model = null)
        {
            var key = "VDA-record|" + recordType + "|" + model;
            return Cache.GetOrAdd(key, _ =>
            {
                var candidates = _templates.Where(t => t.Attribute.Format == "VDA" && t.FirstSegment == recordType).ToList();
                return Pick(Restrict(candidates, model), null, false, false);
            });
        }

        /// <summary>The first record of a VDA template, such as 511 for 4905.</summary>
        public static string? VdaRecordOf(Type type) => _templates.FirstOrDefault(t => t.Type == type)?.FirstSegment;

        private static Type? Match(string format, string id, string? version, string? model, bool eancom, bool eancomS3)
        {
            var candidates = _templates
                .Where(t => string.Equals(t.Attribute.Format, format, StringComparison.OrdinalIgnoreCase) && t.Attribute.Id == id)
                .ToList();

            return Pick(Restrict(candidates, model), version, eancom, eancomS3);
        }

        private static List<Template> Restrict(List<Template> candidates, string? model)
        {
            if (string.IsNullOrEmpty(model))
                return candidates;

            var name = model.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? model[..^4] : model;
            var named = candidates.Where(t => string.Equals(t.AssemblyName, name, StringComparison.OrdinalIgnoreCase)).ToList();

            // An EdiNation model name, such as EdiNation.X12.HIPAA.005010, isn't an assembly here: the match falls back to the version.
            return named.Count > 0 ? named : candidates;
        }

        private static Type? Pick(List<Template> candidates, string? version, bool eancom, bool eancomS3)
        {
            if (candidates.Count == 0)
                return null;

            // The exact version, or a versionless template from the namespace of the version, in the order of the sources.
            foreach (var rank in candidates.Select(c => c.Rank).Distinct().OrderBy(r => r))
            {
                var ranked = candidates.Where(c => c.Rank == rank).ToList();
                var exact = ranked.Where(c => !string.IsNullOrEmpty(version) && c.Attribute.Version == version).ToList();
                if (exact.Count > 0)
                    return Best(exact, eancom, eancomS3);

                var byNamespace = ranked.Where(c => string.IsNullOrEmpty(c.Attribute.Version) && NamespaceHasVersion(c.Type, version)).ToList();
                if (byNamespace.Count > 0)
                    return Best(byNamespace, eancom, eancomS3);
            }

            // Then any versionless template, which ediFabric .NET matches to every version.
            var versionless = candidates.Where(c => string.IsNullOrEmpty(c.Attribute.Version)).ToList();
            if (versionless.Count > 0)
            {
                var rank = versionless.Min(c => c.Rank);
                return Best(versionless.Where(c => c.Rank == rank).ToList(), eancom, eancomS3);
            }

            return null;
        }

        private static Type Best(List<Template> matches, bool eancom, bool eancomS3)
        {
            if (matches.Count > 1)
            {
                // EANCOM templates are in namespaces such as EancomD01B, UN EDIFACT ones in namespaces such as EdifactD01B.
                var byAgency = matches.Where(m => (m.Type.Namespace ?? "").Contains("Eancom", StringComparison.OrdinalIgnoreCase) == eancom).ToList();
                if (byAgency.Count > 0)
                    matches = byAgency;

                // EANCOM templates that come in syntax 3 and 4 are in namespaces ending in .S3 and .S4.
                var bySyntax = matches.Where(m => (m.Type.Namespace ?? "").EndsWith(eancomS3 ? ".S3" : ".S4", StringComparison.Ordinal)).ToList();
                if (bySyntax.Count > 0)
                    matches = bySyntax;
            }

            return matches.OrderBy(m => m.Type.FullName, StringComparer.Ordinal).First().Type;
        }

        private static bool NamespaceHasVersion(Type type, string? version)
        {
            if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(type.Namespace))
                return false;

            var parts = type.Namespace.Split('.');
            var last = parts[^1];
            if ((last == "S3" || last == "S4") && parts.Length > 1)
                last = parts[^2];

            return last.EndsWith(version, StringComparison.OrdinalIgnoreCase);
        }

        // The first record of a VDA message, from the [Segment] attribute of its first property: 511 for 4905.
        private static string? FirstSegment(Type type)
        {
            var first = type.GetProperties()
                .Select(p => (Property: p, Pos: p.GetCustomAttribute<PosAttribute>()?.Pos))
                .Where(p => p.Pos != null)
                .OrderBy(p => p.Pos)
                .Select(p => p.Property.PropertyType)
                .FirstOrDefault();

            return first?.GetCustomAttribute<SegmentAttribute>()?.Id;
        }

        private sealed record Template(Type Type, MessageAttribute Attribute, int Rank, string AssemblyName, string? FirstSegment);
    }
}
