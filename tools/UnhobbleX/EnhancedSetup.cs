// WinlatorXR build: the PowerShell setup scripts ported to C# so the tool needs no PowerShell.
// Ports, with the same checks, the same bytes and the same on-disk formats (the manifest is interchangeable
// with the PowerShell version's):
//   scripts/ME_EnableEnhanced.ps1  -> EnhancedSetup.MeEnhanced
//   scripts/BL2_EnableEnhanced.ps1 -> EnhancedSetup.Bl2Enhanced
//   tools/me_glass_asset.ps1       -> MeGlassAsset.Build + the MePackage reader
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

static class EnhancedSetup
{
    internal static string Sha256HexUpper(string path)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(path))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");   // Get-FileHash returns upper case
    }

    internal static string Sha256HexLower(byte[] data)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    private static bool HashMatches(string path, string expected)
    {
        if (expected == null) return false;
        return string.Equals(Sha256HexUpper(path), expected, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------
    // scripts/ME_EnableEnhanced.ps1
    // ------------------------------------------------------------------
    public static void MeEnhanced(string gameDirectory, bool remove, bool dryRun)
    {
        string gameDir = Path.GetFullPath(gameDirectory);
        string exe = Path.Combine(gameDir, "MirrorsEdge.exe");
        string package = Path.GetFullPath(Path.Combine(gameDir, @"..\TdGame\CookedPC\Effects\PXPar_ImpactEffects.upk"));
        string original = Path.Combine(Path.GetDirectoryName(package), "PX_ImpactEffects.upk");
        string manifestPath = Path.Combine(gameDir, "par_me_install.json");
        string backupRoot = Path.Combine(gameDir, "unhobblex_me_backup");
        string[] targets = {
            Path.Combine(gameDir, "par_allow280.txt"), Path.Combine(gameDir, "par_me_effects.txt"),
            Path.Combine(gameDir, "par_me_private_glass.txt"), package };

        if (System.Diagnostics.Process.GetProcessesByName("MirrorsEdge").Length > 0)
            throw new IOException("Close Mirror's Edge before changing the Mode 3 installation.");
        // Only setting up needs the verified executable; removal restores files this code owns (each checked
        // against its recorded hash), so it still works after a game update.
        if (!remove && (!File.Exists(exe) || !HashMatches(exe, "A0F653B63B299D5D3899B8B4FA6E4D47EEB390BF26B1F020710482EABFE297F0")))
            throw new IOException("Unsupported Mirror's Edge executable.");

        List<Dictionary<string, object>> manifestFiles = null;
        string oldManifestText = null;
        if (File.Exists(manifestPath))
        {
            oldManifestText = File.ReadAllText(manifestPath);
            var man = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(oldManifestText);
            manifestFiles = ManifestFiles(man, targets);
        }

        if (remove)
        {
            if (manifestFiles == null) return;   // 'no owned installation; existing files preserved' - the panel drops the output
            if (dryRun) return;
            // Validate all ownership before any restoration; preserve third-party edits.
            foreach (var entry in manifestFiles)
            {
                string path = (string)entry["path"];
                if (File.Exists(path) && !HashMatches(path, (string)entry["installedHash"]))
                    throw new IOException("Mode 3 file changed after installation; preserved: " + path);
                if ((bool)entry["existed"] && !HashMatches(Path.Combine(backupRoot, (string)entry["backup"]), (string)entry["hash"]))
                    throw new IOException("Original Mode 3 backup hash mismatch.");
            }
            foreach (var entry in manifestFiles)
            {
                string path = (string)entry["path"];
                if ((bool)entry["existed"])
                {
                    File.Copy(Path.Combine(backupRoot, (string)entry["backup"]), path, true);
                    if (!HashMatches(path, (string)entry["hash"])) throw new IOException("Mode 3 restoration verification failed.");
                }
                else if (File.Exists(path)) File.Delete(path);
            }
            File.Delete(manifestPath);
            return;
        }

        if (dryRun)
        {
            if (manifestFiles != null)
                foreach (var entry in manifestFiles)
                {
                    string path = (string)entry["path"];
                    if (File.Exists(path) && !HashMatches(path, (string)entry["installedHash"]))
                        throw new IOException("Mode 3 file changed after installation; preserved: " + path);
                }
            return;
        }

        // Generate and verify the private asset before changing any installed file.
        string generatedRoot = Path.Combine(Path.GetTempPath(), "UnhobbleX-ME-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(generatedRoot);
        string generated = Path.Combine(generatedRoot, "PXPar_ImpactEffects.upk");
        bool writing = false;
        var rollback = new List<Dictionary<string, object>>();
        try
        {
            try { MeGlassAsset.Build(original, generated); }
            catch (Exception ex) { throw new IOException("Could not generate the Mirror's Edge glass package. " + ex.Message); }
            if (manifestFiles == null)
            {
                Directory.CreateDirectory(backupRoot);
                manifestFiles = new List<Dictionary<string, object>>();
                for (int i = 0; i < targets.Length; ++i)
                {
                    bool exists = File.Exists(targets[i]);
                    manifestFiles.Add(new Dictionary<string, object> {
                        { "path", targets[i] }, { "existed", exists }, { "backup", i + ".bin" },
                        { "hash", exists ? (object)Sha256HexUpper(targets[i]) : null }, { "installedHash", null } });
                    if (exists) File.Copy(targets[i], Path.Combine(backupRoot, i + ".bin"), true);
                }
            }
            else
                foreach (var entry in manifestFiles)
                {
                    string path = (string)entry["path"];
                    if (File.Exists(path) && !HashMatches(path, (string)entry["installedHash"]))
                        throw new IOException("Mode 3 file changed after installation; preserved: " + path);
                }
            for (int i = 0; i < targets.Length; ++i)
            {
                bool exists = File.Exists(targets[i]);
                rollback.Add(new Dictionary<string, object> { { "path", targets[i] }, { "existed", exists }, { "backup", Path.Combine(generatedRoot, "rollback-" + i + ".bin") } });
                if (exists) File.Copy(targets[i], (string)rollback[rollback.Count - 1]["backup"], true);
            }
            string privateHash = Sha256HexUpper(generated);
            for (int i = 0; i < 3; ++i) manifestFiles[i]["installedHash"] = "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
            manifestFiles[3]["installedHash"] = privateHash;
            writing = true;
            File.WriteAllText(manifestPath, new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "files", manifestFiles } }));
            File.Copy(generated, package, true);
            for (int i = 0; i < 3; ++i) File.WriteAllBytes(targets[i], new byte[0]);
            foreach (var entry in manifestFiles)
                if (!HashMatches((string)entry["path"], (string)entry["installedHash"]))
                    throw new IOException("Mode 3 installation verification failed.");
        }
        catch
        {
            if (writing)
            {
                foreach (var entry in rollback)
                {
                    string path = (string)entry["path"];
                    if ((bool)entry["existed"]) File.Copy((string)entry["backup"], path, true);
                    else if (File.Exists(path)) File.Delete(path);
                }
                if (oldManifestText != null) File.WriteAllText(manifestPath, oldManifestText);
                else if (File.Exists(manifestPath)) File.Delete(manifestPath);
            }
            throw;
        }
        finally
        {
            try { Directory.Delete(generatedRoot, true); } catch (Exception) { }
        }
    }

    // The manifest validation the script does before anything else: same counts, same restoration targets.
    private static List<Dictionary<string, object>> ManifestFiles(Dictionary<string, object> man, string[] targets)
    {
        var files = man["files"] as object[];
        if (files == null || files.Length != targets.Length) throw new IOException("Invalid Mirror's Edge installation manifest.");
        var list = new List<Dictionary<string, object>>();
        for (int i = 0; i < files.Length; ++i)
        {
            var entry = files[i] as Dictionary<string, object>;
            if (entry == null) throw new IOException("Invalid Mirror's Edge installation manifest.");
            if (!string.Equals((string)entry["path"], targets[i], StringComparison.OrdinalIgnoreCase)
                || !string.Equals((string)entry["backup"], i + ".bin", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Unexpected installation restoration target.");
            if ((bool)entry["existed"] && !File.Exists(Path.Combine(Path.GetDirectoryName(targets[0]), "unhobblex_me_backup", i + ".bin")))
                throw new IOException("Original Mode 3 installation backup is missing.");
            list.Add(entry);
        }
        return list;
    }

    // ------------------------------------------------------------------
    // scripts/BL2_EnableEnhanced.ps1 - removes the old BL2 normal-play bridge SDK mod; the
    // Enhanced effects now run in the loader, so only the removal remains.
    // ------------------------------------------------------------------
    public static void Bl2Enhanced(string gameDirectory, bool remove, bool dryRun)
    {
        if (!remove) throw new IOException("BL2's Enhanced effects run in UnhobbleX's loader now and need no SDK mod. This script only removes the old one (-Remove).");
        string gameDir = Path.GetFullPath(gameDirectory).TrimEnd('\\');
        string gameRoot = Path.GetFullPath(Path.Combine(gameDir, @"..\.."));
        string modDir = Path.Combine(gameRoot, @"sdk_mods\unhobblex_effects");
        string marker = Path.Combine(modDir, "unhobblex.install.json");
        if (!File.Exists(Path.Combine(gameDir, "Borderlands2.exe"))) throw new IOException("Choose the BL2 Binaries\\Win32 directory.");
        if (!Directory.Exists(Path.Combine(gameRoot, @"WillowGame\CookedPCConsole"))) throw new IOException("The supplied directory is not inside the expected BL2 installation layout.");
        if (System.Diagnostics.Process.GetProcessesByName("Borderlands2").Length > 0) throw new IOException("Close BL2 before changing normal-play SDK support.");
        if (!File.Exists(marker)) throw new IOException("No UnhobbleX normal-play bridge installation found.");
        var state = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(marker));
        var hashes = state["hashes"] as Dictionary<string, object>;
        if (hashes == null) throw new IOException("No UnhobbleX normal-play bridge installation found.");
        foreach (string name in new[] { "__init__.py", "runtime.py" })
        {
            string target = Path.Combine(modDir, name);
            if (!HashMatches(target, hashes.ContainsKey(name) ? (string)hashes[name] : null))
                throw new IOException("Bridge file was modified; preserve it manually before removing: " + target);
        }
        if (!dryRun)
        {
            foreach (string name in new[] { "__init__.py", "runtime.py", "unhobblex.install.json" })
            {
                string file = Path.Combine(modDir, name);
                if (File.Exists(file)) File.Delete(file);
            }
            string cache = Path.Combine(modDir, "__pycache__");
            if (Directory.Exists(cache))
                foreach (string file in Directory.GetFiles(cache))
                    if (Regex.IsMatch(Path.GetFileName(file), @"^(__init__|runtime)\.[^.]+\.pyc$")) File.Delete(file);
            foreach (string folder in new[] { cache, modDir })
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
    }
}

// ------------------------------------------------------------------
// tools/me_glass_asset.ps1: the private Mirror's Edge glass package. The weapon_debris system's
// MaxParticles/ParticleReserve 2300/300 become 3500/450 and the package gets a GUID of its own;
// nothing else changes (checked). Same bytes as the script and the older Python tool: the GUID is
// UUIDv5 of (source SHA-256 + asset + sorted capacity JSON) in the URL namespace.
// ------------------------------------------------------------------
sealed class MePackage
{
    public byte[] Data;
    public int Pos;
    public string[] Names;
    public List<Rec> Imports = new List<Rec>();
    public List<Rec> Exports = new List<Rec>();
    public sealed class Rec { public string Name; public int Outer; public int Size; public int Offset; }

    public MePackage(byte[] data)
    {
        Data = data; Pos = 0;
        if (U32() != 2653586369u || U32() != (uint)((43 << 16) | 536)) throw new IOException("Unsupported package build");   // 0x9E2A83C1, 536/43
        U32(); Str();                                   // header size, folder name
        if ((U32() & 0x02000000u) != 0) throw new IOException("Compressed package unsupported");
        int nc = (int)U32(), no = (int)U32(), ec = (int)U32(), eo = (int)U32(), ic = (int)U32(), io = (int)U32();
        Pos = no; Names = new string[nc];
        for (int i = 0; i < nc; ++i) { Names[i] = Str(); Pos += 8; }
        Pos = io;
        for (int i = 0; i < ic; ++i)
        {
            FName(); FName(); int outer = I32();          // package, class, outer
            Imports.Add(new Rec { Name = FName(), Outer = outer });
        }
        Pos = eo;
        for (int i = 0; i < ec; ++i)
        {
            I32(); I32(); int outer = I32();             // class, parent, outer
            string name = FName(); I32(); Pos += 8;       // name, archetype, object flags
            int size = I32(), offset = I32();
            uint components = U32();                      // UE3 before 543 includes the component-map array
            if (components > 10000) throw new IOException("Invalid component map");
            Pos += (int)components * 12 + 4;             // + export flags
            uint generations = U32();
            if (generations > 100) throw new IOException("Invalid generation array");
            Pos += (int)generations * 4 + 16 + 4;
            if (size < 0 || offset < 0 || offset + size > Data.Length) throw new IOException("Invalid export payload");
            Exports.Add(new Rec { Name = name, Outer = outer, Size = size, Offset = offset });
        }
    }

    public uint U32() { uint v = BitConverter.ToUInt32(Data, Pos); Pos += 4; return v; }
    public int I32() { int v = BitConverter.ToInt32(Data, Pos); Pos += 4; return v; }

    public string Str()
    {
        int count = I32();
        if (Math.Abs(count) > 100000) throw new IOException("Invalid string");
        int size = Math.Abs(count);
        Encoding encoding = count < 0 ? Encoding.Unicode : Encoding.GetEncoding(28591);   // Latin-1, or UTF-16LE for a negative count
        if (count < 0) size *= 2;
        string text = encoding.GetString(Data, Pos, size); Pos += size;
        return text.TrimEnd('\0');
    }

    public string FName()
    {
        uint index = U32(), number = U32();
        if (index >= Names.Length) throw new IOException("Invalid name index");
        if (number != 0) return Names[index] + "_" + (number - 1);
        return Names[index];
    }

    public Rec Obj(int index)
    {
        if (index > 0) return Exports[index - 1];
        if (index < 0) return Imports[-index - 1];
        return null;
    }

    public string ObjPath(int index)
    {
        var parts = new List<string>();
        for (int n = 0; n < 32; ++n)
        {
            Rec o = Obj(index);
            if (o == null) break;
            parts.Insert(0, o.Name); index = o.Outer;
        }
        return string.Join(".", parts.ToArray());
    }

    public Rec Export(string path)
    {
        string last = path.Substring(path.LastIndexOf('.') + 1);   // the full path only for exports with that name
        for (int i = 1; i <= Exports.Count; ++i)
            if (string.Equals(Exports[i - 1].Name, last, StringComparison.Ordinal) && string.Equals(ObjPath(i), path, StringComparison.Ordinal))
                return Exports[i - 1];
        throw new IOException("No " + path + " export in the package");
    }

    // The export's 4-byte IntProperty values (all the capacity checks need)
    public Dictionary<string, int> Ints(Rec o)
    {
        Pos = o.Offset + 4; int end = o.Offset + o.Size;
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);   // PS hashtable keys are case-insensitive
        while (Pos < end)
        {
            string label = FName();
            if (string.Equals(label, "None", StringComparison.Ordinal)) return result;
            string kind = FName(); int size = (int)U32(); uint index = U32();
            if (string.Equals(kind, "StructProperty", StringComparison.Ordinal)) FName();
            if (string.Equals(kind, "BoolProperty", StringComparison.Ordinal)) U32();   // ME's 536 build serializes tag booleans as 32-bit
            else
            {
                if (string.Equals(kind, "IntProperty", StringComparison.Ordinal) && size == 4 && index == 0)
                    result[label] = BitConverter.ToInt32(Data, Pos);
                Pos += size;
            }
            if (Pos > end) throw new IOException("Property outside export");
        }
        throw new IOException("No property terminator");
    }
}

static class MeGlassAsset
{
    public static void Build(string source, string output)
    {
        string asset = "PXPar_ImpactEffects.Effects.PX_Impact_Glass_Heli_01";
        var capacity = new Dictionary<string, int>(StringComparer.Ordinal) { { "MaxParticles", 3500 }, { "ParticleReserve", 450 } };
        source = Path.GetFullPath(source); output = Path.GetFullPath(output);
        if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileNameWithoutExtension(output), "PXPar_ImpactEffects", StringComparison.Ordinal))
            throw new IOException("Output must be a separate PXPar_ImpactEffects.upk");
        var p = new MePackage(File.ReadAllBytes(source));
        MePackage.Rec system = p.Export("weapon_debris");
        var props = p.Ints(system);
        if (props["MaxParticles"] != 2300 || props["ParticleReserve"] != 300) throw new IOException("Unsupported authored debris capacity");
        // Local references to meshes/modules/system remain positive exports in the renamed package; external materials retain their original package imports.
        string sourceName = Path.GetFileNameWithoutExtension(source);
        foreach (var o in p.Imports) if (string.Equals(o.Name, sourceName, StringComparison.Ordinal)) throw new IOException("Self-package imports require an explicit remap");

        byte[] data = (byte[])p.Data.Clone();
        p.Pos = system.Offset + 4;
        var changes = new List<Dictionary<string, object>>();
        while (true)
        {
            string label = p.FName();
            if (string.Equals(label, "None", StringComparison.Ordinal)) break;
            string kind = p.FName(); int size = (int)p.U32(); uint index = p.U32();
            if (string.Equals(kind, "StructProperty", StringComparison.Ordinal)) p.FName();
            if (string.Equals(kind, "BoolProperty", StringComparison.Ordinal)) { p.U32(); continue; }
            if (string.Equals(label, "MaxParticles", StringComparison.Ordinal) || string.Equals(label, "ParticleReserve", StringComparison.Ordinal))
            {
                if (!string.Equals(kind, "IntProperty", StringComparison.Ordinal) || size != 4 || index != 0)
                    throw new IOException("Unsupported capacity property layout");
                int old = BitConverter.ToInt32(data, p.Pos);
                int target = capacity[label];
                Array.Copy(BitConverter.GetBytes(target), 0, data, p.Pos, 4);
                changes.Add(new Dictionary<string, object> { { "property", label }, { "offset", p.Pos }, { "before", old }, { "after", target } });
            }
            p.Pos += size;
        }
        if (changes.Count != 2) throw new IOException("Capacity properties were not found exactly once");

        // Separate package identity; exports and all payload sizes stay unchanged. The GUID is UUIDv5 of
        // (source SHA-256 + asset + sorted capacity JSON) in the URL namespace, so every port writes the same package.
        int folder = BitConverter.ToInt32(data, 12);
        int guidPos = 16 + Math.Abs(folder) * (folder < 0 ? 2 : 1) + 4 + 24 + 4;
        string sourceSha = EnhancedSetup.Sha256HexLower(p.Data);
        var keys = new List<string>(capacity.Keys); keys.Sort(StringComparer.Ordinal);
        var pairs = new List<string>();
        foreach (string k in keys) pairs.Add("\"" + k + "\": " + capacity[k]);
        string identity = sourceSha + asset + "{" + string.Join(", ", pairs.ToArray()) + "}";
        byte[] namespaceUrl = { 0x6b, 0xa7, 0xb8, 0x11, 0x9d, 0xad, 0x11, 0xd1, 0x80, 0xb4, 0x00, 0xc0, 0x4f, 0xd4, 0x30, 0xc8 };
        byte[] u;
        using (var sha1 = SHA1.Create()) u = sha1.ComputeHash(Concat(namespaceUrl, Encoding.UTF8.GetBytes(identity)));
        Array.Resize(ref u, 16);
        u[6] = (byte)((u[6] & 0x0F) | 0x50); u[8] = (byte)((u[8] & 0x3F) | 0x80);   // RFC 4122 version 5, variant
        byte[] guid = { u[3], u[2], u[1], u[0], u[5], u[4], u[7], u[6], u[8], u[9], u[10], u[11], u[12], u[13], u[14], u[15] };
        Array.Copy(guid, 0, data, guidPos, 16);
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        File.WriteAllBytes(output, data);

        var check = new MePackage(File.ReadAllBytes(output));
        var checkedInts = check.Ints(check.Export("weapon_debris"));
        foreach (string k in capacity.Keys) if (checkedInts[k] != capacity[k]) throw new IOException("Generated package verification failed");
        // only the GUID and the two values differ from the source: the source with just those bytes taken over must equal the written file
        byte[] expected = (byte[])p.Data.Clone();
        Array.Copy(data, guidPos, expected, guidPos, 16);
        foreach (var c in changes) Array.Copy(data, (int)c["offset"], expected, (int)c["offset"], 4);
        if (check.Data.Length != p.Data.Length || !SequenceEqual(expected, check.Data)) throw new IOException("Unexpected package modification");

        var report = new Dictionary<string, object>
        {
            { "asset", asset }, { "source", source }, { "source_sha256", sourceSha }, { "output", output },
            { "output_sha256", EnhancedSetup.Sha256HexLower(check.Data) }, { "changes", changes }, { "package_guid_offset", guidPos } };
        File.WriteAllText(Path.ChangeExtension(output, ".json"), new JavaScriptSerializer().Serialize(report));
    }

    private static byte[] Concat(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length]; Array.Copy(a, 0, r, 0, a.Length); Array.Copy(b, 0, r, a.Length, b.Length); return r;
    }

    private static bool SequenceEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; ++i) if (a[i] != b[i]) return false;
        return true;
    }
}