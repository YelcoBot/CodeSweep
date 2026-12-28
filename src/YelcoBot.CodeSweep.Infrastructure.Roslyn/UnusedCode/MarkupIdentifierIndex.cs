using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace YelcoBot.CodeSweep.Infrastructure.Roslyn.UnusedCode
{
    /// <summary>
    /// Identifiers found in the markup files (XAML, Web Forms, Razor, Ribbon XML…) under the folders of the projects,
    /// one set per project. Markup wires handlers by name (Click="Save_Click", OnClick="Save_Click", @onclick="Save"),
    /// and Roslyn does not always see those references. A file belongs to the project whose folder contains it (the
    /// deepest one when folders are nested; every project that shares that folder). Files that the project does not
    /// include are read too. <see cref="NameLookup"/> decides which projects count for each element.
    /// Files are read from disk once and cached by last write time and size; the folders are re-enumerated at most
    /// every two seconds.
    /// </summary>
    public sealed class MarkupIdentifierIndex
    {
        private static readonly TimeSpan RecheckInterval = TimeSpan.FromSeconds(2);

        private static readonly HashSet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", "node_modules", "packages", "TestResults"
        };

        private static readonly Regex IdentifierPattern = new Regex(@"[A-Za-z_][A-Za-z0-9_]*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex QualifiedPattern = new Regex(@"[A-Za-z_][A-Za-z0-9_]*(?:[.+][A-Za-z_][A-Za-z0-9_]*)+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly object _gate = new object();
        private readonly Dictionary<string, FileEntry> _files = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);

        private string? _key;
        private long _signature;
        private DateTime _checkedAt;
        private MarkupNames _names = new MarkupNames();

        public MarkupNames GetNames(Solution solution, string? extensions)
        {
            HashSet<string> extensionSet = ParseExtensions(extensions);
            Dictionary<string, List<ProjectId>> folders = GetProjectFolders(solution);
            if (extensionSet.Count == 0 || folders.Count == 0)
                return new MarkupNames();

            string key = string.Join("|", folders.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase).Select(f => f.Key + "=" + string.Join(",", f.Value.Select(id => id.Id))))
                + "#" + string.Join(";", extensionSet.OrderBy(e => e, StringComparer.OrdinalIgnoreCase));

            lock (_gate)
            {
                if (key == _key && DateTime.UtcNow - _checkedAt < RecheckInterval)
                    return _names;

                List<FileInfo> files = GetRoots(folders.Keys).SelectMany(root => EnumerateFiles(root, extensionSet)).ToList();
                long signature = ComputeSignature(files);

                if (key != _key || signature != _signature)
                {
                    _names = Build(files, folders);
                    _key = key;
                    _signature = signature;
                }

                _checkedAt = DateTime.UtcNow;
                return _names;
            }
        }

        internal static IEnumerable<string> Tokenize(string text)
        {
            foreach (Match match in IdentifierPattern.Matches(text))
            {
                yield return match.Value;
            }
        }

        /// <summary>Dotted names ("App.Plugin", "App.Outer+Inner" as "App.Outer.Inner") and every prefix of two or more parts.</summary>
        internal static IEnumerable<string> TokenizeQualified(string text)
        {
            foreach (Match match in QualifiedPattern.Matches(text))
            {
                string[] parts = match.Value.Split('.', '+');
                for (int count = 2; count <= parts.Length; count++)
                {
                    yield return string.Join(".", parts, 0, count);
                }
            }
        }

        private MarkupNames Build(List<FileInfo> files, Dictionary<string, List<ProjectId>> folders)
        {
            MarkupNames names = new MarkupNames();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (FileInfo file in files)
            {
                seen.Add(file.FullName);

                if (!_files.TryGetValue(file.FullName, out FileEntry? entry) || entry.LastWriteUtc != file.LastWriteTimeUtc || entry.Length != file.Length)
                {
                    entry = ReadEntry(file);
                    _files[file.FullName] = entry;
                }

                foreach (ProjectId owner in GetOwners(file.FullName, folders))
                {
                    if (!names.Projects.TryGetValue(owner, out ProjectMarkupNames? project))
                    {
                        project = new ProjectMarkupNames();
                        names.Projects[owner] = project;
                    }

                    project.Identifiers.UnionWith(entry.Identifiers);
                    project.QualifiedNames.UnionWith(entry.QualifiedNames);
                }
            }

            foreach (string stale in _files.Keys.Where(path => !seen.Contains(path)).ToList())
            {
                _files.Remove(stale);
            }

            return names;
        }

        /// <summary>The projects of the deepest project folder that contains the file.</summary>
        private static IReadOnlyList<ProjectId> GetOwners(string path, Dictionary<string, List<ProjectId>> folders)
        {
            for (string? directory = Path.GetDirectoryName(path); !string.IsNullOrEmpty(directory); directory = Path.GetDirectoryName(directory))
            {
                if (folders.TryGetValue(WithSeparator(directory!), out List<ProjectId>? owners))
                    return owners;
            }

            return Array.Empty<ProjectId>();
        }

        private static FileEntry ReadEntry(FileInfo file)
        {
            try
            {
                string text = File.ReadAllText(file.FullName);
                return new FileEntry(
                    file.LastWriteTimeUtc,
                    file.Length,
                    Tokenize(text).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    TokenizeQualified(text).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new FileEntry(file.LastWriteTimeUtc, file.Length, Array.Empty<string>(), Array.Empty<string>());
            }
        }

        private static long ComputeSignature(List<FileInfo> files)
        {
            unchecked
            {
                long signature = files.Count;
                foreach (FileInfo file in files)
                {
                    signature = signature * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(file.FullName);
                    signature = signature * 31 + file.LastWriteTimeUtc.Ticks;
                    signature = signature * 31 + file.Length;
                }

                return signature;
            }
        }

        private static IEnumerable<FileInfo> EnumerateFiles(string root, HashSet<string> extensions)
        {
            Stack<DirectoryInfo> pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(root));

            while (pending.Count > 0)
            {
                DirectoryInfo directory = pending.Pop();
                FileSystemInfo[] entries;
                try
                {
                    entries = directory.GetFileSystemInfos();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (FileSystemInfo entry in entries)
                {
                    if (entry is DirectoryInfo child)
                    {
                        if (!child.Name.StartsWith(".", StringComparison.Ordinal) && !SkippedFolders.Contains(child.Name))
                        {
                            pending.Push(child);
                        }
                    }
                    else if (entry is FileInfo file && extensions.Contains(file.Extension))
                    {
                        yield return file;
                    }
                }
            }
        }

        /// <summary>Each existing project folder (ending with a separator) and the projects that live in it.</summary>
        private static Dictionary<string, List<ProjectId>> GetProjectFolders(Solution solution)
        {
            Dictionary<string, List<ProjectId>> folders = new Dictionary<string, List<ProjectId>>(StringComparer.OrdinalIgnoreCase);

            foreach (Project project in solution.Projects)
            {
                string? directory = string.IsNullOrEmpty(project.FilePath) ? null : Path.GetDirectoryName(project.FilePath);
                if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                    continue;

                string folder = WithSeparator(directory!);
                if (!folders.TryGetValue(folder, out List<ProjectId>? projects))
                {
                    projects = new List<ProjectId>();
                    folders[folder] = projects;
                }

                projects.Add(project.Id);
            }

            return folders;
        }

        /// <summary>Distinct project folders; a folder inside another one is scanned only once.</summary>
        private static List<string> GetRoots(IEnumerable<string> folders)
        {
            List<string> roots = new List<string>();
            foreach (string folder in folders.OrderBy(d => d.Length))
            {
                if (!roots.Any(root => folder.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                {
                    roots.Add(folder);
                }
            }

            return roots;
        }

        private static string WithSeparator(string directory)
        {
            return directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }

        private static HashSet<string> ParseExtensions(string? extensions)
        {
            return new HashSet<string>(
                (extensions ?? string.Empty)
                    .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(e => e.Trim())
                    .Where(e => e.Length > 0)
                    .Select(e => e.StartsWith(".", StringComparison.Ordinal) ? e : "." + e),
                StringComparer.OrdinalIgnoreCase);
        }

        private sealed class FileEntry
        {
            public FileEntry(DateTime lastWriteUtc, long length, string[] identifiers, string[] qualifiedNames)
            {
                LastWriteUtc = lastWriteUtc;
                Length = length;
                Identifiers = identifiers;
                QualifiedNames = qualifiedNames;
            }

            public DateTime LastWriteUtc { get; }

            public long Length { get; }

            public string[] Identifiers { get; }

            public string[] QualifiedNames { get; }
        }
    }

    /// <summary>The names found in the markup files of each project.</summary>
    public sealed class MarkupNames
    {
        public Dictionary<ProjectId, ProjectMarkupNames> Projects { get; } = new Dictionary<ProjectId, ProjectMarkupNames>();
    }

    /// <summary>The names found in the markup files of one project.</summary>
    public sealed class ProjectMarkupNames
    {
        public ISet<string> Identifiers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Dotted names ("App.LoggingModule, App" gives "App.LoggingModule"), with every prefix of two or more parts.</summary>
        public ISet<string> QualifiedNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }
}
