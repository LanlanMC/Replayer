using System;
using System.Collections.Generic;
using System.IO;
using Mono.Cecil;

namespace ResourceEmbedder
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            var libDirs = new List<string>();
            var posArgs = new List<string>();

            foreach (string arg in args)
            {
                if (arg.StartsWith("-lib:", StringComparison.OrdinalIgnoreCase))
                    libDirs.Add(arg.Substring(5));
                else
                    posArgs.Add(arg);
            }

            if (posArgs.Count < 3 || (posArgs.Count - 1) % 2 != 0)
            {
                Console.WriteLine("Usage: ResourceEmbedder [-lib:<dir> ...] <target-dll> <resource-name-1> <resource-file-1> [...]");
                return 1;
            }

            string targetDll = posArgs[0];

            if (!File.Exists(targetDll))
            {
                Console.Error.WriteLine($"Error: Target assembly not found: {targetDll}");
                return 1;
            }

            var resolver = new DefaultAssemblyResolver();
            string? targetDir = Path.GetDirectoryName(targetDll);
            if (!string.IsNullOrEmpty(targetDir))
                resolver.AddSearchDirectory(targetDir);

            foreach (string lib in libDirs)
            {
                if (Directory.Exists(lib))
                    resolver.AddSearchDirectory(lib);
            }

            var readerParams = new ReaderParameters
            {
                ReadWrite = true,
                AssemblyResolver = resolver
            };

            using (var asmDef = AssemblyDefinition.ReadAssembly(targetDll, readerParams))
            {
                for (int i = 1; i < posArgs.Count; i += 2)
                {
                    string resourceName = posArgs[i];
                    string resourceFile = posArgs[i + 1];

                    if (!File.Exists(resourceFile))
                    {
                        Console.Error.WriteLine($"Error: Resource file not found: {resourceFile}");
                        return 1;
                    }

                    byte[] bytes = File.ReadAllBytes(resourceFile);

                    for (int r = asmDef.MainModule.Resources.Count - 1; r >= 0; r--)
                    {
                        if (asmDef.MainModule.Resources[r].Name == resourceName)
                            asmDef.MainModule.Resources.RemoveAt(r);
                    }

                    asmDef.MainModule.Resources.Add(new EmbeddedResource(
                        resourceName,
                        ManifestResourceAttributes.Public,
                        bytes));

                    Console.WriteLine($"Embedded {resourceName} ({bytes.Length} bytes) from {resourceFile}");
                }

                asmDef.Write();
            }

            Console.WriteLine($"Successfully updated resources in {targetDll}");
            return 0;
        }
    }
}
