using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Level5.AudioTool.Core.Cri;

namespace Level5.AudioTool.Tests;

public sealed class CriAcbCommandsTests
{
    [Fact]
    public void StreamPatchPreservesPayloadAndRecordsFinalAwbHash()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string acb = Path.Combine(directory, "sample.acb");
            string awb = Path.Combine(directory, "sample.awb");
            byte[] samples = "HCA\0test"u8.ToArray();
            byte[] bank = new Afs2Bank(2, 0, 4, 2, 32, 0, [new Afs2Entry(7, samples)]).Write();
            var hash = new UtfTable("StreamAwbHash", [[Field("Name", 0x5a, "sample"), Field("Hash", 0x5b, new byte[16])]]);
            var header = new UtfTable("StreamAwbAfs2Header", [[Field("Header", 0x5b, new byte[26])]]);
            var root = new UtfTable("Acb",
                [[Field("StreamAwbHash", 0x5b, hash.Write()), Field("StreamAwbAfs2Header", 0x5b, header.Write())]]);
            File.WriteAllBytes(acb, root.Write());
            File.WriteAllBytes(awb, bank);
            string[] arguments = ["patch-acb-stream-awb", acb, acb, "--awb", awb, "--provenance", "LAT_v1.1.0"];

            CriCommands.Run(arguments, directory, directory);

            byte[] patchedAcb = File.ReadAllBytes(acb);
            byte[] patchedAwb = File.ReadAllBytes(awb);
            var tables = UtfTable.Read(patchedAcb).NestedTables();
            Assert.True(patchedAwb.AsSpan().StartsWith(bank));
            Assert.Equal(samples, Assert.Single(Afs2Bank.Read(patchedAwb).Entries).Data);
            Assert.Equal((uint)(patchedAcb.Length - 8), BinaryPrimitives.ReadUInt32BigEndian(patchedAcb.AsSpan(4)));
            Assert.Equal(MD5.HashData(patchedAwb), Assert.IsType<byte[]>(tables["StreamAwbHash"].Rows[0][1].Value));
            Assert.Equal(patchedAwb[..26], Assert.IsType<byte[]>(tables["StreamAwbAfs2Header"].Rows[0][0].Value));

            CriCommands.Run(arguments, directory, directory);

            Assert.Equal(patchedAcb, File.ReadAllBytes(acb));
            Assert.Equal(patchedAwb, File.ReadAllBytes(awb));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenameUnnamedCueUsesSelectedAwbEntry(bool hasNameRow)
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string source = Path.Combine(directory, "source.acb");
            string target = Path.Combine(directory, "target.acb");
            var cues = new UtfTable("CueTable",
                [[Field("ReferenceType", 0x50, 1), Field("ReferenceIndex", 0x52, 0)],
                 [Field("ReferenceType", 0x50, 1), Field("ReferenceIndex", 0x52, 1)],
                 [Field("ReferenceType", 0x50, 1), Field("ReferenceIndex", 0x52, 2)]]);
            var waveforms = new UtfTable("WaveformTable",
                [[Field("StreamAwbId", 0x52, 7)], [Field("StreamAwbId", 0x52, 11)], [Field("StreamAwbId", 0x52, 17)]]);
            var names = new UtfTable("CueNameTable",
                [[Field("CueIndex", 0x52, 0), Field("CueName", 0x5a, "Existing")],
                 [Field("CueIndex", 0x52, 2), Field("CueName", 0x5a, "")]]);
            if (hasNameRow)
                names.Rows.Add([Field("CueIndex", 0x52, 1), Field("CueName", 0x5a, "")]);
            var root = new UtfTable("Acb",
                [[Field("CueTable", 0x5b, cues.Write()), Field("WaveformTable", 0x5b, waveforms.Write()),
                  Field("CueNameTable", 0x5b, names.Write())]]);
            byte[] original = root.Write();
            File.WriteAllBytes(source, original);

            CriCommands.Run(["rename-acb-cue", "--acb", source, "--output", target,
                "--awb-id", "11", "--cue-name", "", "--new-name", "c01000100_whs00050"], directory, directory);

            var renamed = UtfTable.Read(File.ReadAllBytes(target));
            var rows = renamed.NestedTables()["CueNameTable"].Rows;
            Assert.Equal(3, rows.Count);
            Assert.Equal("Existing", UtfField.Find(rows.Single(row => UtfField.Integer(row, "CueIndex") == 0), "CueName")?.Value);
            Assert.Equal("c01000100_whs00050", UtfField.Find(rows.Single(row => UtfField.Integer(row, "CueIndex") == 1), "CueName")?.Value);
            Assert.Equal("", UtfField.Find(rows.Single(row => UtfField.Integer(row, "CueIndex") == 2), "CueName")?.Value);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal(cues.Write(), Assert.IsType<byte[]>(UtfField.Find(renamed.Rows[0], "CueTable")?.Value));
            Assert.Equal(waveforms.Write(), Assert.IsType<byte[]>(UtfField.Find(renamed.Rows[0], "WaveformTable")?.Value));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void RemovingOneAliasPreservesItsCueAndTheOtherNames()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string source = Path.Combine(directory, "source.acb");
            string target = Path.Combine(directory, "target.acb");
            var cues = new UtfTable("CueTable",
                [[Field("ReferenceType", 0x50, 1), Field("ReferenceIndex", 0x52, 0)],
                 [Field("ReferenceType", 0x50, 1), Field("ReferenceIndex", 0x52, 1)]]);
            var waveforms = new UtfTable("WaveformTable",
                [[Field("StreamAwbId", 0x52, 7)], [Field("StreamAwbId", 0x52, 11)]]);
            var names = new UtfTable("CueNameTable",
                [[Field("CueIndex", 0x52, 0), Field("CueName", 0x5a, "Primary")],
                 [Field("CueIndex", 0x52, 0), Field("CueName", 0x5a, "Alias")],
                 [Field("CueIndex", 0x52, 1), Field("CueName", 0x5a, "Other")]]);

            byte[] original = new UtfTable("Acb",
                [[Field("CueTable", 0x5b, cues.Write()), Field("WaveformTable", 0x5b, waveforms.Write()),
                  Field("CueNameTable", 0x5b, names.Write())]]).Write();
            File.WriteAllBytes(source, original);
            string awb = Path.Combine(directory, "bank.awb");
            File.WriteAllBytes(awb, new Afs2Bank(2, 0, 4, 2, 32, 0,
                [new Afs2Entry(7, "HCA\0first"u8.ToArray()), new Afs2Entry(11, "HCA\0second"u8.ToArray())]).Write());
            Assert.Equal(new[] { "Primary", "Alias" }, ReadNames(source)[0]);

            CriCommands.Run(["delete-acb-cue", "--acb", source, "--output", target, "--cue-name", "Alias"],
                directory, directory);

            byte[] edited = File.ReadAllBytes(target);
            var routedNames = ReadNames(target);
            Assert.Equal("Primary", Assert.Single(routedNames[0]));
            Assert.Equal("Other", Assert.Single(routedNames[1]));
            Assert.Equal(2, UtfTable.Read(edited).NestedTables()["CueTable"].Rows.Count);

            string[][] ReadNames(string acb)
            {
                using var metadata = JsonDocument.Parse(CriCommands.Run(["inspect", awb, "--acb", acb], directory, directory));
                return metadata.RootElement.GetProperty("entries").EnumerateArray()
                    .Select(entry => entry.GetProperty("cue_names").EnumerateArray().Select(name => name.GetString()!).ToArray())
                    .ToArray();
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static UtfField Field(string name, byte type, object value) => new(name, type, value, -1, 0);
}
