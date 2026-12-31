using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using PuddingIngest.Core;

[assembly: TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace PuddingIngest.Tests
{
    internal static class PuddingRegressionTests
    {
        private static void Assert(bool cond, string message)
        {
            if (!cond)
                throw new Exception("ASSERTION FAILED: " + message);
        }

        private static byte[] MakeMinimalTiffWithExifAndMakerNote(
            string exifDate,
            string focusModeAscii,
            ushort? shootingModeVal,
            bool addTag0E2D,
            byte pixelShiftFrames,
            ushort? tag51Code,
            byte[] tag56SeqBytes,
            string subSecOriginal = null)
        {
            // Layout:
            // [0..7]   TIFF Header: "II", 42, ifd0Off=8
            // [8..]    IFD0 (2 entries: 0x0132 DateTime, 0x8769 ExifIFD) -> 2 + 2*12 + 4 = 30 bytes
            // ExifIFD: (2 or 3 entries: 0x9003 DateTimeOriginal, optional 0x9291 SubSecTimeOriginal, 0x927C MakerNote)
            // Strings + MakerNote block placed sequentially after headers.
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("II"));
                bw.Write((ushort)42);
                bw.Write((uint)8);

                bool hasSubSec = subSecOriginal != null;
                byte[] subSecBytes = hasSubSec ? Encoding.ASCII.GetBytes(subSecOriginal + "\0") : null;
                int exifEntryCount = hasSubSec ? 3 : 2;

                int ifd0Off = 8;
                int exifIfdOff = ifd0Off + 2 + 2 * 12 + 4; // 38
                int dataStart = exifIfdOff + 2 + exifEntryCount * 12 + 4;

                byte[] dateBytes = Encoding.ASCII.GetBytes((exifDate ?? "2026:11:03 09:30:00") + "\0");
                int dateOff = dataStart;
                int cursor = dateOff + dateBytes.Length;
                if ((cursor % 2) != 0) cursor++;
                int subSecOff = 0;
                if (hasSubSec && subSecBytes.Length > 4)
                {
                    subSecOff = cursor;
                    cursor += subSecBytes.Length;
                    if ((cursor % 2) != 0) cursor++;
                }
                int mnOff = cursor;

                // Build MakerNote payload starting with "Nikon\0\x02\x10\0\0" (10 bytes) + TIFF "II" header
                byte[] mnBlock;
                using (MemoryStream mnMs = new MemoryStream())
                using (BinaryWriter mnBw = new BinaryWriter(mnMs))
                {
                    mnBw.Write(Encoding.ASCII.GetBytes("Nikon"));
                    mnBw.Write((byte)0);
                    mnBw.Write((byte)2);
                    mnBw.Write((byte)0x10);
                    mnBw.Write((byte)0);
                    mnBw.Write((byte)0);

                    // TIFF header inside MakerNote (offset 0 relative to tiffBase = mnOff + 10)
                    mnBw.Write(Encoding.ASCII.GetBytes("II"));
                    mnBw.Write((ushort)42);
                    mnBw.Write((uint)8); // mnIfd relative to tiffBase

                    List<ushort> tagIds = new List<ushort>();
                    List<ushort> tagTypes = new List<ushort>();
                    List<uint> tagCounts = new List<uint>();
                    List<byte[]> tagPayloads = new List<byte[]>();

                    if (!string.IsNullOrEmpty(focusModeAscii))
                    {
                        byte[] fm = Encoding.ASCII.GetBytes(focusModeAscii + "\0");
                        tagIds.Add(0x0007); tagTypes.Add(2); tagCounts.Add((uint)fm.Length); tagPayloads.Add(fm);
                    }
                    if (shootingModeVal.HasValue)
                    {
                        tagIds.Add(0x0089); tagTypes.Add(3); tagCounts.Add(1);
                        tagPayloads.Add(BitConverter.GetBytes(shootingModeVal.Value));
                    }
                    if (addTag0E2D)
                    {
                        tagIds.Add(0x0E2D); tagTypes.Add(7); tagCounts.Add(4);
                        tagPayloads.Add(new byte[] { 1, 0, 0, 0 });
                    }
                    if (pixelShiftFrames > 0)
                    {
                        byte[] raw5e = new byte[28];
                        Encoding.ASCII.GetBytes("0100").CopyTo(raw5e, 0);
                        raw5e[4] = pixelShiftFrames;
                        tagIds.Add(0x005E); tagTypes.Add(7); tagCounts.Add((uint)raw5e.Length); tagPayloads.Add(raw5e);
                    }
                    if (tag51Code.HasValue)
                    {
                        byte[] raw51 = new byte[16];
                        Encoding.ASCII.GetBytes("0100").CopyTo(raw51, 0);
                        BitConverter.GetBytes(tag51Code.Value).CopyTo(raw51, 10);
                        tagIds.Add(0x0051); tagTypes.Add(7); tagCounts.Add((uint)raw51.Length); tagPayloads.Add(raw51);
                    }
                    if (tag56SeqBytes != null)
                    {
                        byte[] raw56 = new byte[16];
                        Encoding.ASCII.GetBytes("0100").CopyTo(raw56, 0);
                        Array.Copy(tag56SeqBytes, 0, raw56, 4, Math.Min(12, tag56SeqBytes.Length));
                        tagIds.Add(0x0056); tagTypes.Add(7); tagCounts.Add((uint)raw56.Length); tagPayloads.Add(raw56);
                    }

                    int mnDataCursor = 8 + 2 + tagIds.Count * 12 + 4;
                    mnBw.Write((ushort)tagIds.Count);
                    List<byte> mnExtra = new List<byte>();
                    for (int i = 0; i < tagIds.Count; i++)
                    {
                        byte[] p = tagPayloads[i];
                        mnBw.Write(tagIds[i]);
                        mnBw.Write(tagTypes[i]);
                        mnBw.Write(tagCounts[i]);
                        if (p.Length <= 4)
                        {
                            byte[] inline4 = new byte[4];
                            Array.Copy(p, inline4, p.Length);
                            mnBw.Write(inline4);
                        }
                        else
                        {
                            mnBw.Write((uint)mnDataCursor);
                            mnExtra.AddRange(p);
                            mnDataCursor += p.Length;
                        }
                    }
                    mnBw.Write((uint)0);
                    mnBw.Write(mnExtra.ToArray());
                    mnBlock = mnMs.ToArray();
                }

                // Write IFD0
                bw.Write((ushort)2);
                bw.Write((ushort)0x0132); bw.Write((ushort)2); bw.Write((uint)dateBytes.Length); bw.Write((uint)dateOff);
                bw.Write((ushort)0x8769); bw.Write((ushort)4); bw.Write((uint)1); bw.Write((uint)exifIfdOff);
                bw.Write((uint)0);

                // Write ExifIFD
                bw.Write((ushort)exifEntryCount);
                bw.Write((ushort)0x9003); bw.Write((ushort)2); bw.Write((uint)dateBytes.Length); bw.Write((uint)dateOff);
                if (hasSubSec)
                {
                    bw.Write((ushort)0x9291); bw.Write((ushort)2); bw.Write((uint)subSecBytes.Length);
                    if (subSecBytes.Length <= 4)
                    {
                        byte[] inlineSub = new byte[4];
                        Array.Copy(subSecBytes, inlineSub, subSecBytes.Length);
                        bw.Write(inlineSub);
                    }
                    else
                    {
                        bw.Write((uint)subSecOff);
                    }
                }
                bw.Write((ushort)0x927C); bw.Write((ushort)7); bw.Write((uint)mnBlock.Length); bw.Write((uint)mnOff);
                bw.Write((uint)0);

                // Write data strings & MakerNote
                while (ms.Position < dateOff) bw.Write((byte)0);
                bw.Write(dateBytes);
                if (hasSubSec && subSecBytes.Length > 4)
                {
                    while (ms.Position < subSecOff) bw.Write((byte)0);
                    bw.Write(subSecBytes);
                }
                while (ms.Position < mnOff) bw.Write((byte)0);
                bw.Write(mnBlock);
                bw.Write(new byte[256]);
                return ms.ToArray();
            }
        }

        private static byte[] MakeSyntheticMov(string videoFourcc, bool addFl32Audio, bool addNcdtThumb)
        {
            // Minimal valid QuickTime ftyp + moov container for codec/audio/NCDT inspection tests
            byte[] ftypPayload = new byte[12];
            Encoding.ASCII.GetBytes("qt  ").CopyTo(ftypPayload, 0);
            byte[] ftypBox = WrapBox("ftyp", ftypPayload);

            // Video trak: tkhd + mdia(mdhd + hdlr('vide') + minf(stbl(stsd + stts)))
            byte[] tkhd = new byte[84];
            BitConverter.GetBytes(SwapU32(1920u << 16)).CopyTo(tkhd, 76);
            BitConverter.GetBytes(SwapU32(1080u << 16)).CopyTo(tkhd, 80);

            byte[] vMdhd = new byte[24];
            BitConverter.GetBytes(SwapU32(24000)).CopyTo(vMdhd, 12);
            BitConverter.GetBytes(SwapU32(24000)).CopyTo(vMdhd, 16);

            byte[] vHdlr = new byte[16];
            Encoding.ASCII.GetBytes("vide").CopyTo(vHdlr, 8);

            byte[] vEntry = new byte[36];
            BitConverter.GetBytes(SwapU32(36)).CopyTo(vEntry, 0);
            Encoding.ASCII.GetBytes(videoFourcc).CopyTo(vEntry, 4);
            vEntry[32] = 0x07; vEntry[33] = 0x80; // 1920
            vEntry[34] = 0x04; vEntry[35] = 0x38; // 1080
            byte[] vStsdPayload = ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, vEntry);
            byte[] vSttsPayload = new byte[] { 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 24, 0, 0, 3, 232 }; // 24 frames * 1000
            byte[] vStbl = WrapBox("stbl", ConcatBytes(WrapBox("stsd", vStsdPayload), WrapBox("stts", vSttsPayload)));
            byte[] vMinf = WrapBox("minf", vStbl);
            byte[] vMdia = WrapBox("mdia", ConcatBytes(WrapBox("mdhd", vMdhd), WrapBox("hdlr", vHdlr), vMinf));
            byte[] vTrak = WrapBox("trak", ConcatBytes(WrapBox("tkhd", tkhd), vMdia));

            List<byte> moovChildren = new List<byte>();
            moovChildren.AddRange(vTrak);

            if (addFl32Audio)
            {
                byte[] aHdlr = new byte[16];
                Encoding.ASCII.GetBytes("soun").CopyTo(aHdlr, 8);
                byte[] aEntry = new byte[48];
                BitConverter.GetBytes(SwapU32(48)).CopyTo(aEntry, 0);
                Encoding.ASCII.GetBytes("fl32").CopyTo(aEntry, 4);
                // Inside stsdPayload (prefixed with 8 bytes), bytes 32/34/40 correspond to aEntry[24]/[26]/[32]
                aEntry[24] = 0; aEntry[25] = 2;  // 2 channels
                aEntry[26] = 0; aEntry[27] = 32; // 32-bit
                uint srFixed = 48000u << 16;
                BitConverter.GetBytes(SwapU32(srFixed)).CopyTo(aEntry, 32);
                byte[] aStsd = WrapBox("stsd", ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, aEntry));
                byte[] aMdia = WrapBox("mdia", ConcatBytes(WrapBox("hdlr", aHdlr), WrapBox("minf", WrapBox("stbl", aStsd))));
                moovChildren.AddRange(WrapBox("trak", aMdia));
            }

            if (addNcdtThumb)
            {
                byte[] fakeJpg = new byte[64];
                fakeJpg[0] = 0xFF; fakeJpg[1] = 0xD8; fakeJpg[2] = 0xFF; fakeJpg[3] = 0xE0;
                fakeJpg[62] = 0xFF; fakeJpg[63] = 0xD9;
                byte[] ncm1 = WrapBox("NCM1", fakeJpg);
                byte[] ncdt = WrapBox("NCDT", ncm1);
                moovChildren.AddRange(WrapBox("udta", ncdt));
            }

            byte[] moov = WrapBox("moov", moovChildren.ToArray());
            byte[] mdat = WrapBox("mdat", new byte[4096]);
            return ConcatBytes(ftypBox, moov, mdat);
        }

        private static byte[] WrapBox(string type4, byte[] payload)
        {
            uint size = (uint)(8 + payload.Length);
            byte[] res = new byte[size];
            BitConverter.GetBytes(SwapU32(size)).CopyTo(res, 0);
            Encoding.ASCII.GetBytes(type4).CopyTo(res, 4);
            Buffer.BlockCopy(payload, 0, res, 8, payload.Length);
            return res;
        }

        private static byte[] ConcatBytes(params byte[][] parts)
        {
            int len = 0;
            foreach (byte[] p in parts) len += p.Length;
            byte[] res = new byte[len];
            int off = 0;
            foreach (byte[] p in parts)
            {
                Buffer.BlockCopy(p, 0, res, off, p.Length);
                off += p.Length;
            }
            return res;
        }

        private static uint SwapU32(uint v)
        {
            return ((v & 0x000000FFu) << 24) |
                   ((v & 0x0000FF00u) << 8) |
                   ((v & 0x00FF0000u) >> 8) |
                   ((v & 0xFF000000u) >> 24);
        }

        public static int Main(string[] args)
        {
            string testRoot = Path.Combine(Path.GetTempPath(), "Pudding_TestSuite_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(testRoot);
            try
            {
                // C# 7.3 syntax smoke: tuple equality (==/!= on tuples requires C# 7.3; CS8320 on <=7.2)
                Assert((3, 5) == (3, 5) && (3, 5) != (5, 3), "C# 7.3 tuple equality smoke failed in " + nameof(Main));
                Console.WriteLine("[1] Testing FolderNaming (legacy + custom 3-way date styles & Windows sanitization)...");
                DateTime sampleDt = new DateTime(2026, 1, 5);
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "川西/格聂*?", "dot_short") == "2026.1.5 川西_格聂", "dot_short naming mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "Tokyo", "dash_pad") == "2026-01-05_Tokyo", "dash_pad naming mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "Tokyo", "dot_pad") == "2026.01.05_Tokyo", "dot_pad naming mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "", "compact") == "20260105", "compact naming mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dot_pad_space") == "2026.01.05 商拍", "dot_pad_space mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dash_pad_space") == "2026-01-05 商拍", "dash_pad_space mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dot_short_under") == "2026.1.5_商拍", "dot_short_under mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dash_short_space") == "2026-1-5 商拍", "dash_short_space mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "none_pad_space") == "20260105 商拍", "none_pad_space mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "none_short_under") == "20260105_商拍", "none_short must coerce to padded 8-digit");
                Assert(FolderNaming.ComposeStyle("dot", true, true) == "dot_pad_space", "ComposeStyle dot_pad_space mismatch");
                Assert(FolderNaming.ComposeStyle("dash", true, false) == "dash_pad", "ComposeStyle legacy dash_pad mismatch");
                Assert(FolderNaming.ComposeStyle("dot", false, true) == "dot_short", "ComposeStyle legacy dot_short mismatch");
                Assert(FolderNaming.ComposeStyle("none", false, false) == "compact", "ComposeStyle none must coerce to compact");
                Assert(FolderNaming.BuildStylePreview("dot_pad_space") == "2026.06.06 项目名称", "BuildStylePreview mismatch");
                Assert(FolderNaming.BuildStylePreview("dot_short", new DateTime(2026, 12, 19)) == "2026.12.19 项目名称", "BuildStylePreview with selected date (12/19) mismatch");
                Assert(FolderNaming.BuildStylePreview("dot_short", new DateTime(2026, 5, 3)) == "2026.5.3 项目名称", "BuildStylePreview with single-digit selected date (unpadded) mismatch");
                Assert(FolderNaming.BuildStylePreview("dot_pad_space", new DateTime(2026, 5, 3)) == "2026.05.03 项目名称", "BuildStylePreview with single-digit selected date (padded) mismatch");
                Assert(FolderNaming.ComposeStyle("dash", true, false, false) == "dash_pad_under_noyear", "ComposeStyle noyear dash_pad_under mismatch");
                Assert(FolderNaming.ComposeStyle("dot", false, true, false) == "dot_short_space_noyear", "ComposeStyle noyear dot_short_space mismatch");
                Assert(FolderNaming.ComposeStyle("none", false, false, false) == "none_pad_under_noyear", "ComposeStyle noyear none must coerce to padded MMDD");
                Assert(FolderNaming.NormalizeStyle("none_short_space_noyear") == "none_pad_space_noyear", "NormalizeStyle noyear coercion mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dash_pad_under_noyear") == "01-05_商拍", "noyear dash_pad_under folder name mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "dot_short_space_noyear") == "1.5 商拍", "noyear dot_short_space folder name mismatch");
                Assert(FolderNaming.BuildMainFolderName(sampleDt, "商拍", "none_pad_under_noyear") == "0105_商拍", "noyear none_pad_under folder name mismatch");
                Assert(FolderNaming.BuildStylePreview("dot_short_space_noyear", new DateTime(2026, 1, 1)) == "1.1 项目名称", "noyear BuildStylePreview mismatch");

                Console.WriteLine("[2] Testing Binary NEF MakerNote parsing (PixelShift 0x0E2D/0x005E/0x0051, FocusShift 0x0007/0x0089, EXIF date)...");
                string cardDir = Path.Combine(testRoot, "dummy_card");
                Directory.CreateDirectory(cardDir);

                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0001.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 10:00:00", "AF-S", 0x0001, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0001.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 1, 2, 3, 4 });
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0002.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 5, 6, 7, 8 });
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0001.WAV"), Encoding.ASCII.GetBytes("RIFF0000WAVEfmt "));

                // Pixel Shift via 0x005E (8 frames) & 0x0E2D
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0010.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 10:05:00", null, 0x0000, true, 8, null, new byte[] { 1, 0, 0, 1, 1, 0, 0, 0 }));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0011.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 10:05:02", null, 0x0000, false, 8, 10, new byte[] { 1, 0, 0, 1, 2, 0, 0, 0 }));

                // Focus Shift via Tag 0x0007 'FSHIFT' + Tag 0x0089 (0x0024 -> low 3 bits == 4)
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0020.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 10:10:00", "FSHIFT", 0x0024, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0021.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 10:10:03", "AF-S", 0x0024, false, 0, null, null));

                // Rapid Continuous NEFs (5 frames at 10 fps with SubSecTimeOriginal) + Paired JPG on first frame:
                // must remain Standard NEF directly under NEF\ (no NEF\Burst\ split) while preserving millisecond ShootTime!
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0030.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 11:00:00", "AF-C", 0x0001, false, 0, null, null, "00"));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0031.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 11:00:00", "AF-C", 0x0001, false, 0, null, null, "10"));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0032.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 11:00:00", "AF-C", 0x0001, false, 0, null, null, "20"));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0033.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 11:00:00", "AF-C", 0x0001, false, 0, null, null, "30"));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0034.NEF"),
                    MakeMinimalTiffWithExifAndMakerNote("2026:11:03 11:00:00", "AF-C", 0x0001, false, 0, null, null, "40"));
                File.WriteAllBytes(Path.Combine(cardDir, "DSC_0030.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 9, 9 });

                // Video assets: NEV + paired Proxy MP4, ProRes MOV, H265 MOV, R3D inside .RDC + Proxy MP4
                File.WriteAllBytes(Path.Combine(cardDir, "CLIP_001.NEV"), MakeSyntheticMov("nraw", true, true));
                File.WriteAllBytes(Path.Combine(cardDir, "CLIP_001.MP4"), MakeSyntheticMov("hvc1", false, true));
                File.WriteAllBytes(Path.Combine(cardDir, "PRO_001.MOV"), MakeSyntheticMov("apch", false, false));
                File.WriteAllBytes(Path.Combine(cardDir, "HEVC_001.MOV"), MakeSyntheticMov("hvc1", false, false));

                string rdcDir = Path.Combine(cardDir, "A001_C001_0101AB.RDC");
                Directory.CreateDirectory(rdcDir);
                File.WriteAllBytes(Path.Combine(rdcDir, "A001_C001_0101AB_001.R3D"), Encoding.ASCII.GetBytes("RED2" + new string('X', 512)));
                File.WriteAllBytes(Path.Combine(rdcDir, "A001_C001_0101AB_001.MP4"), MakeSyntheticMov("avc1", false, false));

                IngestRules rules = new IngestRules();
                ScanResult sr = MediaScanner.Scan(cardDir, rules, CancellationToken.None);

                Assert(sr.Stats[MediaCategories.NEF].Count == 10, "Expected 10 NEF items, got " + sr.Stats[MediaCategories.NEF].Count);
                Assert(sr.Stats[MediaCategories.NEF].SubCounts["PixelShift"] == 2, "Expected 2 PixelShift");
                Assert(sr.Stats[MediaCategories.NEF].SubCounts["FocusShift"] == 2, "Expected 2 FocusShift");
                Assert(!sr.Stats[MediaCategories.NEF].SubCounts.ContainsKey("Burst"), "Burst classification must be retired");
                Assert(sr.Stats[MediaCategories.NEF].SubCounts["Standard"] == 6, "Expected 6 Standard NEF");
                Assert(sr.Stats[MediaCategories.JPG].SubCounts["Paired"] == 2, "Expected 2 Paired JPG");
                Assert(sr.Stats[MediaCategories.JPG].SubCounts["Solo"] == 1, "Expected 1 Solo JPG");
                Assert(sr.Stats[MediaCategories.NEV].SubCounts["RAW"] == 1 && sr.Stats[MediaCategories.NEV].SubCounts["Proxy"] == 1, "NEV RAW+Proxy mismatch");
                Assert(sr.Stats[MediaCategories.R3D].SubCounts["RAW"] == 1 && sr.Stats[MediaCategories.R3D].SubCounts["Proxy"] == 1, "R3D RAW+Proxy mismatch");
                Assert(sr.Stats[MediaCategories.ProRes].Count == 1, "ProRes count mismatch");
                Assert(sr.Stats[MediaCategories.H265].Count == 1, "H265 count mismatch");

                MediaItem dsc1 = sr.Items.First(x => x.FileName == "DSC_0001.NEF");
                Assert(dsc1.HasVoiceMemo && dsc1.PairedVoiceFileName == "DSC_0001.WAV", "Voice memo should attach to DSC_0001.NEF");
                Assert(sr.EarliestShootDate.HasValue && sr.EarliestShootDate.Value.Year == 2026 && sr.EarliestShootDate.Value.Month == 11, "Earliest shoot date extraction mismatch");

                Console.WriteLine("[3] Testing SafeCopier copy, SHA-256 verification, Proxy separation & Flat NEF timeline...");
                IngestRules groupedRules = new IngestRules
                {
                    GroupPixelShift = true,
                    GroupFocusShift = true,
                    MergeRawJpg = true,
                    SeparateNevProxy = true,
                    SeparateR3dProxy = true
                };

                string outGrouped = Path.Combine(testRoot, "out_grouped");
                SafeCopier copier = new SafeCopier();
                CopyExecutionResult copyRes = copier.Execute(sr.Items, outGrouped, "copy", groupedRules, CancellationToken.None, null, null);
                Assert(copyRes.Succeeded && copyRes.SuccessCount == sr.Items.Count, "SafeCopier failed");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0001.NEF")), "Standard NEF must land directly under NEF\\");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0001.WAV")), "Paired WAV missing under NEF\\");
                Assert(!Directory.Exists(Path.Combine(outGrouped, "NEF", "Standard")), "Legacy NEF\\Standard folder must not be created");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0030.NEF"))
                    && File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0030.JPG"))
                    && !Directory.Exists(Path.Combine(outGrouped, "NEF", "Burst")),
                    "Rapid continuous NEFs & merged paired JPG must stay flat under NEF\\ without creating NEF\\Burst\\");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "PixelShift", "DSC_0010_2P", "DSC_0010.NEF")), "PixelShift group missing");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "FocusShift", "DSC_0020_2P", "DSC_0020.NEF")), "FocusShift group missing");
                Assert(File.Exists(Path.Combine(outGrouped, "NEV", "Proxy", "CLIP_001.MP4")), "NEV Proxy separation missing");
                Assert(File.Exists(Path.Combine(outGrouped, "R3D", "Proxy", "A001_C001_0101AB_001.MP4")), "R3D Proxy separation missing");
                Assert(File.Exists(Path.Combine(outGrouped, "R3D", "A001_C001_0101AB.RDC", "A001_C001_0101AB_001.R3D")), "RDC preservation missing");
                Assert(File.Exists(copyRes.ReportPath), "SHA-256 manifest report missing");
                Assert(copyRes.CopiedVideoRawPaths.Count == 2, "Expected 2 copied RAW video paths for transcoder handoff");

                Console.WriteLine("[4] Testing Pudding Standalone Video RAW Proxy Layout & QuickTime Metadata Inspection...");
                string copiedNevPath = Path.Combine(outGrouped, "NEV", "CLIP_001.NEV");
                string copiedR3dPath = Path.Combine(outGrouped, "R3D", "A001_C001_0101AB.RDC", "A001_C001_0101AB_001.R3D");
                Assert(File.Exists(copiedNevPath) && File.Exists(Path.Combine(outGrouped, "NEV", "Proxy", "CLIP_001.MP4")),
                    "Separated NEV RAW + Proxy layout must be preserved cleanly");
                Assert(File.Exists(copiedR3dPath) && File.Exists(Path.Combine(outGrouped, "R3D", "Proxy", "A001_C001_0101AB_001.MP4")),
                    "Separated R3D RDC + Proxy layout must be preserved cleanly");
                string renamedR3dCopy = Path.Combine(testRoot, "RENAMED_NEV_AS.R3D");
                File.Copy(copiedNevPath, renamedR3dCopy);
                MovInspectionResult qtFromRenamed = MediaMetadataParser.InspectMovMetadata(renamedR3dCopy);
                Assert(qtFromRenamed != null && qtFromRenamed.Width == 1920 && qtFromRenamed.Height == 1080,
                    "MediaMetadataParser must inspect QuickTime dimensions even when .NEV is renamed to .R3D");

                Console.WriteLine("[5] Testing Incremental Skip + Dual-Camera Conflict Auto-Rename (_1.NEF / _1.WAV)...");
                CopyExecutionResult incRes = copier.Execute(sr.Items, outGrouped, "copy", groupedRules, CancellationToken.None, null, null);
                Assert(incRes.SkippedCount == sr.Items.Count && incRes.SuccessCount == 0, "Incremental skip mismatch");

                // Overwrite source DSC_0001.NEF & .WAV with different bytes -> must rename target to DSC_0001_1.NEF / .WAV
                string camB = Path.Combine(testRoot, "camB");
                Directory.CreateDirectory(camB);
                File.WriteAllBytes(Path.Combine(camB, "DSC_0001.NEF"), Encoding.ASCII.GetBytes("II\x2a\x00" + "DifferentCamB"));
                File.WriteAllBytes(Path.Combine(camB, "DSC_0001.WAV"), Encoding.ASCII.GetBytes("RIFF9999WAVEcamB"));
                ScanResult camBSr = MediaScanner.Scan(camB, rules, CancellationToken.None);
                CopyExecutionResult colRes = copier.Execute(camBSr.Items, outGrouped, "copy", groupedRules, CancellationToken.None, null, null);
                Assert(colRes.SuccessCount == 1, "Collision copy failed");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0001_1.NEF")), "Dual-camera _1.NEF collision rename missing");
                Assert(File.Exists(Path.Combine(outGrouped, "NEF", "DSC_0001_1.WAV")), "Dual-camera _1.WAV synced rename missing");

                Console.WriteLine("[6] Testing Safe Cut (verifies SHA-256 then deletes source)...");
                string cutSrc = Path.Combine(testRoot, "cut_card");
                Directory.CreateDirectory(cutSrc);
                File.WriteAllBytes(Path.Combine(cutSrc, "CUT_TEST.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:03 12:00:00", null, 0, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(cutSrc, "CUT_TEST.WAV"), Encoding.ASCII.GetBytes("RIFFcutwavdata"));
                ScanResult cutSr = MediaScanner.Scan(cutSrc, rules, CancellationToken.None);
                string cutOut = Path.Combine(testRoot, "cut_out");
                CopyExecutionResult cutRes = copier.Execute(cutSr.Items, cutOut, "cut", rules, CancellationToken.None, null, null);
                Assert(cutRes.Succeeded && !File.Exists(Path.Combine(cutSrc, "CUT_TEST.NEF")) && !File.Exists(Path.Combine(cutSrc, "CUT_TEST.WAV")), "Safe Cut failed to remove source after SHA-256 verification");
                Assert(File.Exists(Path.Combine(cutOut, "NEF", "CUT_TEST.NEF")) && File.Exists(Path.Combine(cutOut, "NEF", "CUT_TEST.WAV")), "Safe Cut destination files missing");

                Console.WriteLine("[7] Testing NevR3dRenamer (scan, conflict guard, execute & Undo rollback)...");
                string renDir = Path.Combine(testRoot, "renamer_test");
                Directory.CreateDirectory(renDir);
                File.WriteAllBytes(Path.Combine(renDir, "VID_01.NEV"), new byte[] { 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(renDir, "VID_02.NEV"), new byte[] { 4, 5, 6 });
                File.WriteAllBytes(Path.Combine(renDir, "VID_02.R3D"), new byte[] { 7, 8, 9 }); // intentional conflict
                NevR3dRenamer renamer = new NevR3dRenamer(Path.Combine(testRoot, "history.json"));
                List<RenameItem> renItems = renamer.Scan(new string[] { renDir }, ".NEV", ".R3D", true);
                Assert(renItems.Count == 2, "Expected 2 .NEV files");
                Assert(renItems.Any(x => x.SrcName == "VID_01.NEV" && x.Status == "READY"), "VID_01 should be READY");
                Assert(renItems.Any(x => x.SrcName == "VID_02.NEV" && x.Status == "CONFLICT"), "VID_02 should be CONFLICT");
                int rOk, rSkip, rErr;
                renamer.ExecuteRename(renItems, false, out rOk, out rSkip, out rErr);
                Assert(rOk == 1 && rSkip == 1 && rErr == 0, "Rename counts mismatch");
                Assert(File.Exists(Path.Combine(renDir, "VID_01.R3D")) && File.Exists(Path.Combine(renDir, "VID_02.NEV")), "Rename conflict guard failed");
                int uFail; string uMsg;
                int uOk = renamer.UndoLastBatch(out uFail, out uMsg);
                Assert(uOk == 1 && uFail == 0 && File.Exists(Path.Combine(renDir, "VID_01.NEV")), "Renamer Undo rollback failed");

                Console.WriteLine("[8] Testing GetDiskFreeBytes fallback for non-existent nested directory...");
                long freeBytes = DriveService.GetDiskFreeBytes(Path.Combine(testRoot, "deep", "nonexistent", "dir"));
                Assert(freeBytes > 0, "Expected positive free disk bytes");

                Console.WriteLine("[9] Testing SettingsStore / TranscoderBridge path & JSON roundtrip...");
                IngestSettings testSet = IngestSettings.CreateDefault();
                Assert(!testSet.ShowLogPanel, "Default ShowLogPanel should be false for compact layout");
                Assert(testSet.ThemeBackgroundId == "mica", "Default ThemeBackgroundId should be mica");
                testSet.TargetRootDir = @"D:\Footage";
                testSet.ThemeAccentId = "custom";
                testSet.CustomAccentHex = "#10B981";
                testSet.ThemeBackgroundId = "custom";
                testSet.CustomBackgroundHex = "#162822";
                testSet.AutoStartTranscode = true;
                testSet.InspectorViewMode = "list";
                testSet.ShowLogPanel = true;
                using (MemoryStream ms = new MemoryStream())
                {
                    var ser = new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(IngestSettings));
                    ser.WriteObject(ms, testSet);
                    byte[] rawJson = ms.ToArray();
                    using (MemoryStream msIn = new MemoryStream(rawJson))
                    {
                        IngestSettings round = (IngestSettings)ser.ReadObject(msIn);
                        Assert(round.TargetRootDir == @"D:\Footage" && round.ThemeAccentId == "custom"
                            && round.CustomAccentHex == "#FF10B981"
                            && round.ThemeBackgroundId == "custom" && round.CustomBackgroundHex == "#FF162822"
                            && round.AutoStartTranscode && round.InspectorViewMode == "list" && round.ShowLogPanel,
                            "IngestSettings JSON roundtrip mismatch");
                    }
                }
                string legacyRenameJsonPath = Path.Combine(testRoot, "legacy_rename_settings.json");
                File.WriteAllText(legacyRenameJsonPath, "{\"SettingsVersion\":3,\"RenameNevToR3d\":true,\"TargetRootDir\":\"E:\\\\Card\"}");
                IngestSettings legacyRenameLoaded = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyRenameJsonPath);
                Assert(legacyRenameLoaded.TargetRootDir == @"E:\Card" && legacyRenameLoaded.CustomAccentHex == "#FF0078D4",
                    "Expected SettingsStore to ignore removed RenameNevToR3d key cleanly and default CustomAccentHex");
                string defOut = TranscoderBridge.ResolveDefaultProResOutputDir(@"D:\Footage\2026-11-03_Genyen", "");
                Assert(defOut == @"D:\Footage\2026-11-03_Genyen\ProRes", "Default ProRes output folder mismatch");

                Console.WriteLine("[10] Testing IngestThumbnailService (NEF IFD1 + Orientation 6, NEV NCDT NCM1, JPG & ThumbCache)...");
                byte[] sampleJpgBytes;
                using (var bmp = new System.Drawing.Bitmap(120, 80))
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                using (var jpgMs = new MemoryStream())
                {
                    g.Clear(System.Drawing.Color.DarkOrange);
                    g.FillRectangle(System.Drawing.Brushes.DeepSkyBlue, 10, 10, 40, 20);
                    bmp.Save(jpgMs, System.Drawing.Imaging.ImageFormat.Jpeg);
                    sampleJpgBytes = jpgMs.ToArray();
                }

                // Pad sampleJpgBytes to >= 1024 bytes for embedded TIFF JPEG candidate check
                byte[] paddedJpg = sampleJpgBytes;
                if (paddedJpg.Length < 1400)
                {
                    using (var pMs = new MemoryStream())
                    {
                        pMs.Write(sampleJpgBytes, 0, sampleJpgBytes.Length - 2);
                        byte[] pad = new byte[1400 - sampleJpgBytes.Length];
                        pMs.Write(pad, 0, pad.Length);
                        pMs.WriteByte(0xFF);
                        pMs.WriteByte(0xD9);
                        paddedJpg = pMs.ToArray();
                    }
                }

                string jpgThumbPath = Path.Combine(testRoot, "thumb_direct.jpg");
                File.WriteAllBytes(jpgThumbPath, paddedJpg);
                MediaItem jpgThumbItem = new MediaItem { SourcePath = jpgThumbPath, FileName = "thumb_direct.jpg", Category = MediaCategories.JPG };
                bool needShell;
                ThumbnailResult jpgRes1 = IngestThumbnailService.ExtractFastThumbnail(jpgThumbItem, 320, out needShell);
                Assert(jpgRes1.Success && jpgRes1.Bitmap != null && jpgRes1.Bitmap.PixelWidth == 120 && jpgRes1.Bitmap.PixelHeight == 80,
                    "Direct JPG thumbnail extraction failed");
                ThumbnailResult jpgRes2 = IngestThumbnailService.ExtractFastThumbnail(jpgThumbItem, 320, out needShell);
                Assert(jpgRes2.Success && jpgRes2.SourceLabel == "本地缓存", "Expected disk cache hit on second extraction");

                // Synthetic NEF with Orientation=6 (90 deg CW -> 120x80 becomes 80x120) and IFD1 pointing to paddedJpg
                string nefThumbPath = Path.Combine(testRoot, "thumb_orient.nef");
                using (var fs = File.Create(nefThumbPath))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(Encoding.ASCII.GetBytes("II"));
                    bw.Write((ushort)42);
                    bw.Write((uint)8); // IFD0 offset

                    // IFD0: 1 entry (0x0112 Orientation = 6), nextIfdOff -> 8 + 2 + 12 + 4 = 26
                    bw.Write((ushort)1);
                    bw.Write((ushort)0x0112); bw.Write((ushort)3); bw.Write((uint)1); bw.Write((ushort)6); bw.Write((ushort)0);
                    bw.Write((uint)26); // IFD1 offset

                    // IFD1: 2 entries (0x0201 offset, 0x0202 len), nextIfd = 0 -> total = 2 + 24 + 4 = 30 -> jpegOff = 56
                    uint jpgOff = 56;
                    bw.Write((ushort)2);
                    bw.Write((ushort)0x0201); bw.Write((ushort)4); bw.Write((uint)1); bw.Write(jpgOff);
                    bw.Write((ushort)0x0202); bw.Write((ushort)4); bw.Write((uint)1); bw.Write((uint)paddedJpg.Length);
                    bw.Write((uint)0);
                    bw.Write(paddedJpg);
                }
                MediaItem nefThumbItem = new MediaItem { SourcePath = nefThumbPath, FileName = "thumb_orient.nef", Category = MediaCategories.NEF };
                ThumbnailResult nefRes = IngestThumbnailService.ExtractFastThumbnail(nefThumbItem, 320, out needShell);
                Assert(nefRes.Success && nefRes.Bitmap != null && nefRes.Bitmap.PixelWidth == 80 && nefRes.Bitmap.PixelHeight == 120,
                    "Expected NEF IFD1 thumbnail rotated by EXIF Orientation 6 to 80x120");

                // Synthetic NEV with moov -> udta -> NCDT -> NCM1
                string nevThumbPath = Path.Combine(testRoot, "thumb_clip.nev");
                Func<string, byte[], byte[]> makeBox = delegate(string fcc, byte[] payload)
                {
                    byte[] box = new byte[8 + payload.Length];
                    uint sz = (uint)box.Length;
                    box[0] = (byte)(sz >> 24); box[1] = (byte)(sz >> 16); box[2] = (byte)(sz >> 8); box[3] = (byte)sz;
                    Encoding.ASCII.GetBytes(fcc).CopyTo(box, 4);
                    Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
                    return box;
                };
                byte[] ncm1Box = makeBox("NCM1", paddedJpg);
                byte[] ncdtBox = makeBox("NCDT", ncm1Box);
                byte[] udtaBox = makeBox("udta", ncdtBox);
                byte[] moovBox = makeBox("moov", udtaBox);
                byte[] ftypBox = makeBox("ftyp", Encoding.ASCII.GetBytes("qt  \0\0\0\0qt  "));
                using (var fs = File.Create(nevThumbPath))
                {
                    fs.Write(ftypBox, 0, ftypBox.Length);
                    fs.Write(moovBox, 0, moovBox.Length);
                }
                MediaItem nevThumbItem = new MediaItem { SourcePath = nevThumbPath, FileName = "thumb_clip.nev", Category = MediaCategories.NEV };
                ThumbnailResult nevRes = IngestThumbnailService.ExtractFastThumbnail(nevThumbItem, 320, out needShell);
                Assert(nevRes.Success && nevRes.Bitmap != null && nevRes.SourceLabel.Contains("NCM1"),
                    "Expected NEV NCDT/NCM1 thumbnail extraction");

                Console.WriteLine("[11] Testing Pudding ThemeCatalog background presets & custom color derivation...");
                Assert(PuddingIngest.Core.ThemeCatalog.Backgrounds.Count == 7,
                    "Expected 7 curated background presets in Pudding (including Liquid Glass & Pudding Yellow)");
                Assert(PuddingIngest.Core.ThemeCatalog.Palettes.Count == 7
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("glass") == "glass"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeBackgroundId("glass") == "glass"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("pudding") == "pudding"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("green") == "green"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("nikon") == "pudding"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("amber") == "pudding",
                    "Expected 7 curated accent palettes including Liquid Glass & Pudding Yellow, with legacy nikon/amber migrating to pudding");
                Assert(PuddingIngest.Core.ThemeCatalog.Palettes[5].Id == "glass"
                    && PuddingIngest.Core.ThemeCatalog.Backgrounds[5].Id == "glass"
                    && PuddingIngest.Core.ThemeCatalog.Palettes[6].Id == "pudding"
                    && PuddingIngest.Core.ThemeCatalog.Palettes[6].Name == "焦糖琥珀"
                    && PuddingIngest.Core.ThemeCatalog.Backgrounds[6].Id == "pudding",
                    "Liquid Glass must align at 6th position and 焦糖琥珀/Pudding must align at 7th position across Accent and Background rows");
                string[] bgIds = new string[] { "mica", "pure", "neutral", "slate", "warm", "glass", "pudding" };
                foreach (string bgId in bgIds)
                {
                    var inDark = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, bgId, null, true);
                    var inLight = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, bgId, null, true);
                    Assert(!string.IsNullOrEmpty(inDark.WindowBgHex) && !string.IsNullOrEmpty(inLight.WindowBgHex),
                        "Surface palette hex missing for preset: " + bgId);
                    Assert(inDark.UsesMica == (bgId == "mica")
                        && inDark.UsesMicaAlt == (bgId == "glass" || bgId == "pudding")
                        && !inDark.UsesAcrylic
                        && inDark.IsLiquidGlass == (bgId == "glass")
                        && inDark.IsFrostedPudding == (bgId == "pudding")
                        && !inLight.EffectiveDark && inDark.EffectiveDark,
                        "Expected Mica/MicaAlt/LiquidGlass/FrostedPudding & EffectiveDark semantics for preset: " + bgId);
                }
                Assert(PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "glass", null).DisplayLabel == "液态玻璃"
                    && PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "glass", null).DisplayLabel == "液态玻璃",
                    "Liquid Glass background preset display label must resolve to 液态玻璃");
                Assert(PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "pudding", null).DisplayLabel == "奶油布丁"
                    && PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "pudding", null).DisplayLabel == "焦糖布丁",
                    "Pudding background preset display labels must resolve to 奶油布丁 (light) and 焦糖布丁 (dark)");
                Assert(Math.Abs(PuddingIngest.Core.ThemeCatalog.StepFontScaleValue(1.00, 1) - 1.12) < 0.001
                    && Math.Abs(PuddingIngest.Core.ThemeCatalog.StepFontScaleValue(1.12, 1) - 1.25) < 0.001
                    && Math.Abs(PuddingIngest.Core.ThemeCatalog.StepFontScaleValue(1.25, 1) - 1.25) < 0.001
                    && Math.Abs(PuddingIngest.Core.ThemeCatalog.StepFontScaleValue(1.00, -1) - 0.90) < 0.001
                    && Math.Abs(PuddingIngest.Core.ThemeCatalog.StepFontScaleValue(0.90, -1) - 0.90) < 0.001,
                    "StepFontScaleValue (Ctrl +/-) must step cleanly through 90%/100%/112%/125% and clamp at bounds");
                foreach (var palCheck in PuddingIngest.Core.ThemeCatalog.Palettes)
                {
                    Assert(!string.Equals(palCheck.Id, "nikon", StringComparison.OrdinalIgnoreCase),
                        "Legacy nikon preset must be removed after merging into pudding");
                    double darkBtnCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.DarkAccentHex, palCheck.DarkTextHex);
                    double lightBtnCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.LightAccentHex, palCheck.LightTextHex);
                    Assert(darkBtnCr >= 4.5 && lightBtnCr >= 4.5,
                        string.Format("Preset accent {0} button text contrast below 4.5 AA threshold (dark={1:F2} light={2:F2})", palCheck.Id, darkBtnCr, lightBtnCr));
                    double darkHoverCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.DarkHoverHex, palCheck.DarkTextHex);
                    double darkPressedCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.DarkPressedHex, palCheck.DarkTextHex);
                    double lightHoverCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.LightHoverHex, palCheck.LightTextHex);
                    double lightPressedCr = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(palCheck.LightPressedHex, palCheck.LightTextHex);
                    Assert(darkHoverCr >= 4.5 && darkPressedCr >= 4.5,
                        string.Format("Preset accent {0} DARK hover/pressed text contrast below 4.5 AA threshold (hover={1:F2} pressed={2:F2})", palCheck.Id, darkHoverCr, darkPressedCr));
                    Assert(lightHoverCr >= 4.5 && lightPressedCr >= 4.5,
                        string.Format("Preset accent {0} LIGHT hover/pressed text contrast below 4.5 AA threshold (hover={1:F2} pressed={2:F2})", palCheck.Id, lightHoverCr, lightPressedCr));
                }
                var customDarkIn = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "custom", "#162822");
                Assert(customDarkIn.EffectiveDark && !customDarkIn.UsesMica && customDarkIn.WindowBgHex == "#FF162822",
                    "Dark custom background should resolve EffectiveDark=true");

                var customLightIn = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "custom", "#ECE6D8");
                Assert(!customLightIn.EffectiveDark && !customLightIn.UsesMica && customLightIn.WindowBgHex == "#FFECE6D8",
                    "Light custom background should resolve EffectiveDark=false");

                var badHexFallback = PuddingIngest.Core.ThemeCatalog.NormalizeCustomBackgroundHex("not-a-color", "#FF181A1F");
                Assert(badHexFallback == "#FF181A1F", "Invalid custom hex should normalize to fallback");

                // Custom accent color derivation, extreme-luminance clamping, contrast & persistence
                Assert(PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("custom") == "custom"
                    && PuddingIngest.Core.ThemeCatalog.NormalizeAccentId("nonexistent") == "blue",
                    "Accent ID normalization mismatch");
                Assert(PuddingIngest.Core.ThemeCatalog.NormalizeCustomAccentHex("invalid", "#FFD99000") == "#FFD99000",
                    "Invalid custom accent hex should normalize to fallback");

                string[] testCustomAccents = new string[] { "#10B981", "#000000", "#FFFFFF", "#FFFF00", "#3B82F6", "#EC4899" };
                foreach (string hex in testCustomAccents)
                {
                    var accIn = PuddingIngest.Core.ThemeCatalog.ResolveAccentPalette("custom", hex);
                    Assert(accIn.Id == "custom" && !string.IsNullOrEmpty(accIn.DarkAccentHex) && !string.IsNullOrEmpty(accIn.LightAccentHex),
                        "Custom accent palette resolution failed for: " + hex);

                    double cDarkBtn = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.DarkAccentHex, accIn.DarkTextHex);
                    double cLightBtn = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.LightAccentHex, accIn.LightTextHex);
                    double cDarkVis = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.DarkAccentHex, "#FF181A1F");
                    double cLightVis = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.LightAccentHex, "#FFFFFFFF");
                    double cDarkInfo = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.DarkInfoFgHex, "#FF22252D");
                    double cLightInfo = PuddingIngest.Core.ThemeCatalog.GetContrastRatio(accIn.LightInfoFgHex, "#FFF8F9FA");
                    Assert(cDarkBtn >= 4.5 && cLightBtn >= 4.5,
                        string.Format("Custom accent {0} text contrast below 4.5: dark={1:F2} light={2:F2}", hex, cDarkBtn, cLightBtn));
                    Assert(cDarkVis >= 3.0 && cLightVis >= 2.5,
                        string.Format("Custom accent {0} surface visibility low: dark={1:F2} light={2:F2}", hex, cDarkVis, cLightVis));
                    Assert(cDarkInfo >= 4.5 && cLightInfo >= 4.5,
                        string.Format("Custom accent {0} badge contrast low: dark={1:F2} light={2:F2}", hex, cDarkInfo, cLightInfo));
                }

                Assert(PuddingIngest.Core.ThemeCatalog.GetContrastingTextHex("#FFFF00") == "#FF0E1116"
                    && PuddingIngest.Core.ThemeCatalog.GetContrastingTextHex("#003366") == "#FFFFFFFF",
                    "Tray/button contrasting text polarity check failed");

                int[] dlgCustomColors = PuddingIngest.Core.ThemeCatalog.BuildColorDialogCustomColors();
                Assert(dlgCustomColors != null && dlgCustomColors.Length == 16,
                    "Expected 16 Win32 custom colors for ColorDialog");

                Console.WriteLine("[12] Testing sleep guard, disk space warning logic, and tray icon fallback...");
                bool inSleepOn = PuddingIngest.Core.Win11Backdrop.SetSystemSleepPrevented(true);
                bool inSleepOff = PuddingIngest.Core.Win11Backdrop.SetSystemSleepPrevented(false);
                Assert(inSleepOn && inSleepOff,
                    "Expected SetSystemSleepPrevented(true/false) to succeed on calling thread");

                string nonExistentSub = Path.Combine(testRoot, "nonexistent_lvl1", "nonexistent_lvl2");
                long freeIn1 = PuddingIngest.Core.DriveService.GetDiskFreeBytes(testRoot);
                long freeIn2 = PuddingIngest.Core.DriveService.GetDiskFreeBytes(nonExistentSub);
                Assert(freeIn1 > 0 && freeIn2 > 0,
                    "Expected positive free bytes for existing and future output directories");

                const long GB = 1024L * 1024L * 1024L;
                var inUnk = PuddingIngest.Core.DriveService.EvaluateDiskSpace(-1, 5 * GB, "D:\\");
                Assert(inUnk.Status == PuddingIngest.Core.DiskSpaceStatus.Unknown,
                    "Expected Unknown status when free < 0");

                var inInsuff = PuddingIngest.Core.DriveService.EvaluateDiskSpace(8 * GB, 10 * GB, "D:\\");
                Assert(inInsuff.Status == PuddingIngest.Core.DiskSpaceStatus.Insufficient && inInsuff.ShortageBytes == 2 * GB,
                    "Expected Insufficient status with 2 GB shortage");

                var inLow = PuddingIngest.Core.DriveService.EvaluateDiskSpace(12 * GB, 8 * GB, "D:\\");
                Assert(inLow.Status == PuddingIngest.Core.DiskSpaceStatus.LowHeadroom && inLow.RemainingAfterBytes == 4 * GB,
                    "Expected LowHeadroom status when post-write remaining (4 GB) < 5 GB reserve");

                var inIdleLow = PuddingIngest.Core.DriveService.EvaluateDiskSpace(8 * GB, 0, "D:\\");
                Assert(inIdleLow.Status == PuddingIngest.Core.DiskSpaceStatus.LowHeadroom,
                    "Expected idle LowHeadroom status when drive free (8 GB) < 10 GB threshold");

                var inOk = PuddingIngest.Core.DriveService.EvaluateDiskSpace(100 * GB, 20 * GB, "D:\\");
                Assert(inOk.Status == PuddingIngest.Core.DiskSpaceStatus.Ok && inOk.RemainingAfterBytes == 80 * GB,
                    "Expected Ok status when post-write remaining (80 GB) >= 5 GB reserve");

                using (var puddingTray = PuddingIngest.Core.ThemeCatalog.CreateSafeTrayIcon("#FFD99000", "#FF0E1116"))
                {
                    Assert(puddingTray != null && puddingTray.Width > 0, "Expected valid fallback tray icon");
                }

                // [13] PreventSystemSleep defaults, legacy v1 migration, and explicit false preservation
                Console.WriteLine("[13] Testing PreventSystemSleep defaults, legacy migration, and false persistence...");
                string sleepDir = Path.Combine(testRoot, "sleep_settings");
                Directory.CreateDirectory(sleepDir);
                string inLegacyPath = Path.Combine(sleepDir, "ingest_v1.json");
                File.WriteAllText(inLegacyPath, "{\"DarkTheme\":true,\"UiFontScale\":1.0}");
                var loadedInLegacy = PuddingIngest.Core.SettingsStore.LoadFromFile(inLegacyPath);
                Assert(loadedInLegacy.PreventSystemSleep && loadedInLegacy.SettingsVersion >= 2,
                    "Expected Pudding legacy settings without PreventSystemSleep to migrate to true");
                loadedInLegacy.PreventSystemSleep = false;
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedInLegacy, inLegacyPath);
                var reloadedInFalse = PuddingIngest.Core.SettingsStore.LoadFromFile(inLegacyPath);
                Assert(!reloadedInFalse.PreventSystemSleep && reloadedInFalse.SettingsVersion >= 2,
                    "Expected Pudding explicit PreventSystemSleep=false to persist across save/reload");

                // [14] Dual-destination mirror backup, secondary failure safe-cut protection, non-overwriting manifests (TXT/CSV/MHL), and fast mode MHL skipping
                Console.WriteLine("[14] Testing DIT dual-destination backup, safe-cut secondary protection, non-overwriting manifests & fast mode...");
                string dualSrc = Path.Combine(testRoot, "dual_src");
                string dualPrim = Path.Combine(testRoot, "dual_primary");
                string dualSec = Path.Combine(testRoot, "dual_secondary");
                Directory.CreateDirectory(dualSrc);
                string sampleJpgSrc = Path.Combine(dualSrc, "DSC_9001.JPG");
                File.WriteAllBytes(sampleJpgSrc, BuildTestJpegWithExifAndXmp("NIKON Z 8", "NIKKOR Z 50mm f/1.2 S", 50, 14, 10, 1, 200, 100, 5));
                string sampleWavSrc = Path.Combine(dualSrc, "DSC_9001.WAV");
                File.WriteAllBytes(sampleWavSrc, new byte[] { 0x52, 0x49, 0x46, 0x46, 0x24, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 });

                var dualScan = PuddingIngest.Core.MediaScanner.Scan(dualSrc, new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None);
                Assert(dualScan.Items.Count == 1 && dualScan.Items[0].HasVoiceMemo, "Expected 1 JPG with paired WAV memo");
                var dualCopier = new PuddingIngest.Core.SafeCopier();
                var resDual1 = dualCopier.Execute(
                    dualScan.Items, dualPrim, dualSec, "copy", "strict", true,
                    new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None, null, null);
                Assert(resDual1.Succeeded && resDual1.ErrorCount == 0 && resDual1.SecondaryErrorCount == 0,
                    "Expected dual-destination copy + strict physical read-back SHA256 to succeed");
                Assert(File.Exists(resDual1.ReportPath) && File.Exists(resDual1.SecondaryReportPath),
                    "Expected timestamped TXT manifests on both primary and secondary drives");
                Assert(File.Exists(resDual1.CsvReportPath) && File.Exists(resDual1.MhlReportPath),
                    "Expected primary CSV and ASC MHL v1.1 manifest files in strict mode");
                string secRel = dualScan.Items[0].GetTargetRelativePath(new PuddingIngest.Core.IngestRules());
                string primOutFile = Path.Combine(dualPrim, secRel);
                string secOutFile = Path.Combine(dualSec, secRel);
                Assert(File.Exists(primOutFile) && File.Exists(secOutFile),
                    "Expected media file mirrored to both primary and secondary directories");
                string mhlXml = File.ReadAllText(resDual1.MhlReportPath, Encoding.UTF8);
                Assert(mhlXml.IndexOf("<hashlist version=\"1.1\">", StringComparison.Ordinal) >= 0
                    && mhlXml.IndexOf("<sha256>", StringComparison.Ordinal) >= 0,
                    "Expected valid ASC MHL v1.1 XML content with <sha256>");
                string csvText = File.ReadAllText(resDual1.CsvReportPath, Encoding.UTF8);
                Assert(csvText.IndexOf("DSC_9001.JPG", StringComparison.Ordinal) >= 0
                    && csvText.IndexOf(secOutFile, StringComparison.Ordinal) >= 0,
                    "Expected CSV manifest containing both asset and secondary mirror path");

                // Test non-overwriting manifests on a subsequent run AND fast mode honestly skipping .mhl while writing .txt + .csv
                System.Threading.Thread.Sleep(50);
                var resDual2 = dualCopier.Execute(
                    dualScan.Items, dualPrim, dualSec, "copy", "buffered", true,
                    new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None, null, null);
                Assert(resDual2.Succeeded && resDual2.ReportPath != resDual1.ReportPath,
                    "Expected second run manifest not to overwrite the first manifest: " + resDual1.ReportPath + " vs " + resDual2.ReportPath);
                Assert(File.Exists(resDual1.ReportPath) && File.Exists(resDual2.ReportPath)
                    && File.Exists(resDual2.CsvReportPath) && string.IsNullOrEmpty(resDual2.MhlReportPath),
                    "Expected both historic and latest manifest TXT files to coexist and fast mode to skip .mhl");

                // Test Safe-Cut card preservation both when secondary root fails AND when secondary subdir fails mid-stream
                string cutSrcDir = Path.Combine(testRoot, "cut_guard_src");
                string cutPrimDir = Path.Combine(testRoot, "cut_guard_prim");
                string cutBadSecFile = Path.Combine(testRoot, "cut_guard_bad_sec_file");
                Directory.CreateDirectory(cutSrcDir);
                File.WriteAllText(cutBadSecFile, "blocking file instead of directory");
                string cutAsset = Path.Combine(cutSrcDir, "DSC_9002.JPG");
                File.WriteAllBytes(cutAsset, BuildTestJpegWithExifAndXmp("NIKON Z 9", "NIKKOR Z 85mm f/1.2 S", 85, 12, 10, 1, 500, 64, 4));
                var cutScan = PuddingIngest.Core.MediaScanner.Scan(cutSrcDir, new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None);
                var resCutBlocked = dualCopier.Execute(
                    cutScan.Items, cutPrimDir, cutBadSecFile, "cut", "strict", false,
                    new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None, null, null);
                Assert(!resCutBlocked.Succeeded && resCutBlocked.SecondaryErrorCount > 0 && File.Exists(cutAsset),
                    "Expected Safe-Cut to preserve source card file when secondary mirror root fails");

                // Mid-stream secondary subfolder failure (primary succeeds, secondary fails on file write)
                string cutSubSecDir = Path.Combine(testRoot, "cut_guard_subsec");
                Directory.CreateDirectory(cutSubSecDir);
                string cutRel = cutScan.Items[0].GetTargetRelativePath(new PuddingIngest.Core.IngestRules());
                string blockedSecSub = Path.Combine(cutSubSecDir, Path.GetDirectoryName(cutRel));
                File.WriteAllText(blockedSecSub, "blocking subdir inside secondary");
                var resCutMidFail = dualCopier.Execute(
                    cutScan.Items, cutPrimDir, cutSubSecDir, "cut", "strict", false,
                    new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None, null, null);
                Assert(!resCutMidFail.Succeeded && resCutMidFail.ErrorCount == 0 && resCutMidFail.SecondaryErrorCount == 1
                    && File.Exists(Path.Combine(cutPrimDir, cutRel)) && File.Exists(cutAsset),
                    "Expected Primary file written, Secondary error tracked cleanly, and Safe-Cut source file preserved");

                // [15] EXIF Camera/Lens/Exposure, Star Rating (TIFF 0x4746 & XMP xmp:Rating), ReadOnly Camera Protection & v3 migration
                Console.WriteLine("[15] Testing EXIF metadata, Star Rating (0x4746 + XMP), ReadOnly lock & Settings v3 migration...");
                string exifDir = Path.Combine(testRoot, "exif_cull");
                Directory.CreateDirectory(exifDir);
                string jpgXmpPath = Path.Combine(exifDir, "DSC_1001.JPG");
                File.WriteAllBytes(jpgXmpPath, BuildTestJpegWithExifAndXmp("NIKON Z 8", "NIKKOR Z 24-70mm f/2.8 S", 35, 28, 10, 1, 250, 400, 4));
                string nefRatPath = Path.Combine(exifDir, "DSC_1002.NEF");
                File.WriteAllBytes(nefRatPath, BuildTestTiffExifWithRating("NIKON Z 6_3", "NIKKOR Z 70-200mm f/2.8 VR S", 200, 28, 10, 1, 1000, 800, 5));
                string lockedMovPath = Path.Combine(exifDir, "DSC_1003.MOV");
                File.WriteAllBytes(lockedMovPath, new byte[] { 0, 0, 0, 12, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'q', (byte)'t', 0x20, 0x20 });
                File.SetAttributes(lockedMovPath, FileAttributes.ReadOnly);

                try
                {
                    var cullScan = PuddingIngest.Core.MediaScanner.Scan(exifDir, new PuddingIngest.Core.IngestRules(), System.Threading.CancellationToken.None);
                    Assert(cullScan.Items.Count == 3, "Expected 3 culling test items");
                    PuddingIngest.Core.MediaItem itJpg = null, itNef = null, itMov = null;
                    foreach (var mi in cullScan.Items)
                    {
                        if (mi.FileName == "DSC_1001.JPG") itJpg = mi;
                        else if (mi.FileName == "DSC_1002.NEF") itNef = mi;
                        else if (mi.FileName == "DSC_1003.MOV") itMov = mi;
                    }
                    Assert(itJpg != null && itJpg.CameraModel == "NIKON Z 8" && itJpg.LensModel == "NIKKOR Z 24-70mm f/2.8 S",
                        "Expected JPG EXIF camera & lens parsed cleanly, got: " + (itJpg != null ? itJpg.CameraModel + " / " + itJpg.LensModel : "null"));
                    Assert(itJpg.FocalLengthText == "35mm" && itJpg.ApertureText == "f/2.8" && itJpg.ShutterSpeedText == "1/250s" && itJpg.IsoText == "ISO 400",
                        "Expected JPG exposure parsed cleanly, got: " + itJpg.ExifSummary);
                    Assert(itJpg.StarRating == 4 && itJpg.IsStarOrProtected && itJpg.RatingLockBadge == "★4",
                        "Expected JPG APP1 XMP StarRating=4");

                    Assert(itNef != null && itNef.CameraModel == "NIKON Z 6_3" && itNef.StarRating == 5 && itNef.IsoText == "ISO 800",
                        "Expected NEF TIFF 0x4746 StarRating=5 & EXIF parsed cleanly, got: " + (itNef != null ? itNef.RatingLockBadge + " " + itNef.ExifSummary : "null"));

                    Assert(itMov != null && itMov.IsProtected && itMov.IsStarOrProtected && itMov.RatingLockBadge.IndexOf("锁定", StringComparison.Ordinal) >= 0,
                        "Expected ReadOnly file detected as IsProtected lock");

                    string v2Path = Path.Combine(exifDir, "ingest_v2.json");
                    File.WriteAllText(v2Path, "{\"SettingsVersion\":2,\"DarkTheme\":true,\"PreventSystemSleep\":true}");
                    var migratedV3 = PuddingIngest.Core.SettingsStore.LoadFromFile(v2Path);
                    Assert(migratedV3.SettingsVersion >= 3 && migratedV3.ExportMhlCsv && migratedV3.WriteVerifyMode == "strict",
                        "Expected Settings v2 -> v3 migration enabling ExportMhlCsv & strict WriteVerifyMode");
                }
                finally
                {
                    try { if (File.Exists(lockedMovPath)) File.SetAttributes(lockedMovPath, FileAttributes.Normal); } catch { }
                }

                // [16]-[17] Transcoder-specific tests have been cleanly separated into transcoder/Tests/TranscoderRegressionTests.cs
                // so Pudding Ingest builds and tests with zero dependency on transcoder/.

                // [18] H.264 dynamic category, >10MB trailing moov inspection, all-stsd walk, mvhd creation/resolution, Other junk default-uncheck
                Console.WriteLine("[18] Testing H.264 detection, >10MB trailing moov, multi-stsd, mvhd metadata & Other junk default-uncheck...");
                string h264Dir = Path.Combine(testRoot, "H264Card");
                string h264Dst = Path.Combine(testRoot, "H264Dest");
                Directory.CreateDirectory(h264Dir);
                Directory.CreateDirectory(h264Dst);

                string bigMp4Path = Path.Combine(h264Dir, "BIG_H264.MP4");
                DateTime utcShoot = new DateTime(2026, 5, 1, 14, 30, 0, DateTimeKind.Utc);
                WriteH264TestMov(bigMp4Path, "avc1", 3840, 2160, 11 * 1024 * 1024 + 65536, true, "mp4a", utcShoot, 10u, null);
                File.SetLastWriteTimeUtc(bigMp4Path, utcShoot.AddSeconds(5));

                string localClockPath = Path.Combine(h264Dir, "X264_CLIP.MOV");
                DateTime localClockPseudoUtc = new DateTime(2026, 5, 2, 10, 15, 0, DateTimeKind.Utc);
                DateTime localMtime = new DateTime(2026, 5, 2, 10, 15, 4, DateTimeKind.Local);
                WriteH264TestMov(localClockPath, "X264", 1920, 1080, 128, true, "lpcm", localClockPseudoUtc, 5u, null);
                File.SetLastWriteTime(localClockPath, localMtime);
                File.WriteAllBytes(Path.Combine(h264Dir, "X264_CLIP.WAV"), new byte[64]);

                string audioTagOnlyPath = Path.Combine(h264Dir, "AUDIO_X264_TEXT.MOV");
                WriteH264TestMov(audioTagOnlyPath, null, 0, 0, 128, true, "lpcm", utcShoot, 4u, "Lavf60.16.100 x264");

                string legacyMovPath = Path.Combine(h264Dir, "LEGACY_OLD.MOV");
                WriteH264TestMov(legacyMovPath, "wmv3", 1280, 720, 128, false, null, utcShoot, 3u, null);

                string junkBinPath = Path.Combine(h264Dir, "NC_FIRM.BIN");
                File.WriteAllBytes(junkBinPath, new byte[128]);

                var bigMovMeta = MediaMetadataParser.InspectMovMetadata(bigMp4Path, File.GetLastWriteTime(bigMp4Path));
                Assert(bigMovMeta.VideoCodecs.Contains("avc1") && !bigMovMeta.VideoCodecs.Contains("mp4a"),
                    "Expected trailing-moov >10MB MP4 to locate avc1 after leading mp4a audio track");
                Assert(bigMovMeta.Width == 3840 && bigMovMeta.Height == 2160,
                    "Expected visual sample entry dimensions 3840x2160 from avc1 stsd");
                Assert(Math.Abs(bigMovMeta.DurationSeconds - 10.0) < 0.05,
                    "Expected mvhd duration 10.0s");
                Assert(bigMovMeta.CreationTime.HasValue && Math.Abs((bigMovMeta.CreationTime.Value.ToUniversalTime() - utcShoot).TotalSeconds) < 2.0,
                    "Expected mvhd UTC creation timestamp to resolve accurately");

                var localMovMeta = MediaMetadataParser.InspectMovMetadata(localClockPath, File.GetLastWriteTime(localClockPath));
                Assert(localMovMeta.VideoCodecs.Contains("X264") && localMovMeta.CreationTime.HasValue
                    && Math.Abs((localMovMeta.CreationTime.Value - localMtime).TotalMinutes) < 2.0,
                    "Expected camera local-clock mvhd timestamp to reconcile against file mtime");

                var audioOnlyMeta = MediaMetadataParser.InspectMovMetadata(audioTagOnlyPath, File.GetLastWriteTime(audioTagOnlyPath));
                Assert(audioOnlyMeta.VideoCodecs.Count == 0,
                    "Expected lowercase 'x264' text in udta/meta without video track NOT to match as H264");

                var h264Rules = new IngestRules();
                var h264Scan = MediaScanner.Scan(h264Dir, h264Rules, CancellationToken.None);
                Assert(h264Scan.Stats[MediaCategories.H264].Count == 2,
                    string.Format("Expected 2 H264 clips, got {0}", h264Scan.Stats[MediaCategories.H264].Count));

                MediaItem bigItem = null, x264Item = null, audioItem = null, legacyItem = null, binItem = null;
                foreach (var it in h264Scan.Items)
                {
                    if (it.FileName == "BIG_H264.MP4") bigItem = it;
                    else if (it.FileName == "X264_CLIP.MOV") x264Item = it;
                    else if (it.FileName == "AUDIO_X264_TEXT.MOV") audioItem = it;
                    else if (it.FileName == "LEGACY_OLD.MOV") legacyItem = it;
                    else if (it.FileName == "NC_FIRM.BIN") binItem = it;
                }
                Assert(bigItem != null && bigItem.Category == MediaCategories.H264 && bigItem.Subcategory == "Video" && bigItem.IsSelected,
                    "Expected BIG_H264.MP4 in H264 category and selected by default");
                Assert(bigItem.VideoCodec != null && bigItem.VideoCodec.IndexOf("avc1", StringComparison.OrdinalIgnoreCase) >= 0
                    && bigItem.VideoCodec.IndexOf("3840", StringComparison.Ordinal) >= 0
                    && bigItem.VideoCodec.IndexOf("2160", StringComparison.Ordinal) >= 0,
                    "Expected BIG_H264.MP4 VideoCodec to include avc1 and 3840x2160");
                Assert(bigItem.GetTargetRelativePath(h264Rules).IndexOf(Path.Combine("H264", string.Empty).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) >= 0,
                    "Expected BIG_H264.MP4 target relative path under H264\\ subfolder");
                Assert(x264Item != null && x264Item.Category == MediaCategories.H264 && x264Item.HasVoiceMemo
                    && string.Equals(Path.GetFileName(x264Item.PairedVoicePath), "X264_CLIP.WAV", StringComparison.OrdinalIgnoreCase),
                    "Expected X264_CLIP.WAV to attach to X264_CLIP.MOV in VoicePriorityOrder");
                Assert(audioItem != null && audioItem.Category == MediaCategories.Other && audioItem.IsSelected,
                    "Expected AUDIO_X264_TEXT.MOV to fall back to Other while staying selected");
                Assert(legacyItem != null && legacyItem.Category == MediaCategories.Other && legacyItem.IsSelected,
                    "Expected unknown-codec LEGACY_OLD.MOV to fall back to Other while staying selected");
                Assert(binItem != null && binItem.Category == MediaCategories.Other && !binItem.IsSelected,
                    "Expected non-media NC_FIRM.BIN in Other to default to IsSelected=false");

                List<MediaItem> h264Selected = new List<MediaItem>();
                foreach (var it in h264Scan.Items)
                {
                    if (it.IsSelected) h264Selected.Add(it);
                }
                Assert(h264Selected.Count == 4 && !h264Selected.Contains(binItem),
                    string.Format("Expected 4 selected items (excluding NC_FIRM.BIN), got {0}", h264Selected.Count));

                var h264Copier = new SafeCopier();
                var h264CopyRes = h264Copier.Execute(
                    h264Selected, h264Dst, null, "copy", "fast", false,
                    h264Rules, CancellationToken.None, null, null);
                Assert(h264CopyRes.Succeeded && h264CopyRes.ErrorCount == 0, "Expected H.264 SafeCopier run to succeed");
                Assert(h264CopyRes.CopiedVideoRawPaths.Count == 0,
                    "Expected H.264 clips NOT to enqueue into CopiedVideoRawPaths for NXTranscode auto-handoff");
                Assert(File.Exists(Path.Combine(h264Dst, bigItem.GetTargetRelativePath(h264Rules))),
                    "Expected BIG_H264.MP4 copied into H264 target folder");
                Assert(!File.Exists(Path.Combine(h264Dst, binItem.GetTargetRelativePath(h264Rules))),
                    "Expected unchecked NC_FIRM.BIN NOT to be copied when copying default selection");

                // [19] Atomic .nxpart write + crash cleanup + MediaItem DurationSeconds UI propagation
                Console.WriteLine("[19] Testing atomic .nxpart write, orphan cleanup & video DurationSeconds propagation...");
                Assert(bigItem.HasDuration && Math.Abs(bigItem.DurationSeconds - 10.0) < 0.05
                    && bigItem.DurationText == "0:10" && bigItem.ThumbCornerBadge == "0:10",
                    "Expected BIG_H264.MP4 DurationText and ThumbCornerBadge to format 0:10");
                Assert(bigItem.MediaSpecSummary.IndexOf("avc1", StringComparison.OrdinalIgnoreCase) >= 0
                    && bigItem.MediaSpecSummary.IndexOf("0:10", StringComparison.Ordinal) >= 0,
                    "Expected BIG_H264.MP4 MediaSpecSummary to contain duration and codec");
                Assert(bigItem.ThumbnailToolTip.IndexOf("0:10", StringComparison.Ordinal) >= 0,
                    "Expected BIG_H264.MP4 ThumbnailToolTip to include video duration");

                MediaItem longDurItem = new MediaItem { DurationSeconds = 3665.0, StarRating = 4 };
                Assert(longDurItem.DurationText == "1:01:05" && longDurItem.HasThumbCornerBadge
                    && longDurItem.ThumbCornerBadge == "★4 · 1:01:05",
                    "Expected combined star + >=1h duration corner badge formatting");

                // Write an orphaned .nxpart in source folder -> MediaScanner must ignore it
                File.WriteAllBytes(Path.Combine(h264Dir, "GHOST.NEV" + SafeCopier.TempPartSuffix), new byte[64]);
                var scanWithPart = MediaScanner.Scan(h264Dir, h264Rules, CancellationToken.None);
                foreach (var it in scanWithPart.Items)
                {
                    Assert(!it.FileName.EndsWith(SafeCopier.TempPartSuffix, StringComparison.OrdinalIgnoreCase),
                        "MediaScanner must skip leftover *.nxpart temp files");
                }

                // Orphan .nxpart cleanup & clean commit in SafeCopier
                string atomicDst = Path.Combine(testRoot, "AtomicDest");
                Directory.CreateDirectory(Path.Combine(atomicDst, "H264"));
                string stalePart = Path.Combine(atomicDst, "H264", "ORPHAN.MP4" + SafeCopier.TempPartSuffix);
                File.WriteAllBytes(stalePart, new byte[256]);
                var atomicCopier = new SafeCopier();
                var atomicRes = atomicCopier.Execute(
                    new List<MediaItem> { x264Item }, atomicDst, null, "copy", "strict", true,
                    h264Rules, CancellationToken.None, null, null);
                Assert(atomicRes.Succeeded && atomicRes.ErrorCount == 0, "Expected atomic SafeCopier run to succeed");
                Assert(!File.Exists(stalePart), "Expected stale ORPHAN.MP4.nxpart to be cleaned up at batch start");
                string committedX264 = Path.Combine(atomicDst, x264Item.GetTargetRelativePath(h264Rules));
                Assert(File.Exists(committedX264) && !File.Exists(committedX264 + SafeCopier.TempPartSuffix),
                    "Expected final file committed and .nxpart removed after verification");

                // Aborted copy must not leave either partial target or leftover .nxpart
                string abortDst = Path.Combine(testRoot, "AbortDest");
                CancellationTokenSource preCancel = new CancellationTokenSource();
                preCancel.Cancel();
                var abortRes = atomicCopier.Execute(
                    new List<MediaItem> { x264Item }, abortDst, null, "copy", "strict", false,
                    h264Rules, preCancel.Token, null, null);
                string abortedTarget = Path.Combine(abortDst, x264Item.GetTargetRelativePath(h264Rules));
                Assert(abortRes.WasAborted && !File.Exists(abortedTarget) && !File.Exists(abortedTarget + SafeCopier.TempPartSuffix),
                    "Expected cancelled SafeCopier run to leave neither partial file nor .nxpart");

                // [20] Verify progress phase, parallel dual-drive verify, cancellable dedup, scanner progress/WAV size & card history
                Console.WriteLine("[20] Testing verify progress, parallel dual-drive verify, cancellable dedup, scanner progress & card fingerprint...");
                string perfSrcDir = Path.Combine(testRoot, "PerfCard");
                string perfPriDst = Path.Combine(testRoot, "PerfPrimaryDst");
                string perfSecDst = Path.Combine(testRoot, "PerfSecondaryDst");
                Directory.CreateDirectory(perfSrcDir);

                byte[] bigPayload = new byte[4 * 1024 * 1024];
                for (int bi = 0; bi < bigPayload.Length; bi += 4093)
                    bigPayload[bi] = (byte)(bi & 0xFF);
                File.WriteAllBytes(Path.Combine(perfSrcDir, "DSC_8001.JPG"), bigPayload);
                File.WriteAllBytes(Path.Combine(perfSrcDir, "DSC_8001.WAV"), new byte[12345]);
                byte[] nefMini = BuildTestTiffExifWithRating("NIKON Z 8", "NIKKOR Z 24-70mm f/2.8 S", 50, 28, 10, 1, 250, 200, 3);
                byte[] nefPadded = new byte[512 * 1024];
                Buffer.BlockCopy(nefMini, 0, nefPadded, 0, nefMini.Length);
                File.WriteAllBytes(Path.Combine(perfSrcDir, "DSC_8002.NEF"), nefPadded);

                int discoverCallbacks = 0;
                int lastParseCount = 0;
                int lastParseTotal = 0;
                var perfRules = new IngestRules();
                var perfScan = MediaScanner.Scan(perfSrcDir, perfRules, CancellationToken.None, delegate(int c, int t, string st)
                {
                    if (st == "discover") discoverCallbacks++;
                    else if (st == "parse") { lastParseCount = c; lastParseTotal = t; }
                });
                Assert(discoverCallbacks >= 1, "Expected MediaScanner discover progress callback to fire");
                Assert(lastParseTotal == 3 && lastParseCount == 3 && perfScan.Items.Count == 2,
                    string.Format("Expected MediaScanner parse progress 3/3 (2 paired items), got {0}/{1} ({2} items)",
                        lastParseCount, lastParseTotal, perfScan.Items.Count));
                MediaItem perfJpg = perfScan.Items.FirstOrDefault(delegate(MediaItem m) { return m.FileName == "DSC_8001.JPG"; });
                Assert(perfJpg != null && perfJpg.HasVoiceMemo && perfJpg.PairedVoiceSizeBytes == 12345,
                    string.Format("Expected cached PairedVoiceSizeBytes == 12345, got {0}", perfJpg != null ? perfJpg.PairedVoiceSizeBytes : -1));

                // Dual-drive parallel verify & weighted progress phases ("copy" + "verify")
                var dualPhases = new List<string>();
                double maxCopyPct = -1;
                double maxVerifyPct = -1;
                var perfCopier = new SafeCopier();
                var dualRes = perfCopier.Execute(
                    new List<MediaItem> { perfJpg }, perfPriDst, perfSecDst, "copy", "strict", false,
                    perfRules, CancellationToken.None,
                    delegate(CopyProgressSnapshot snap)
                    {
                        if (!string.IsNullOrEmpty(snap.CurrentPhase))
                            dualPhases.Add(snap.CurrentPhase);
                        if (snap.CurrentPhase == "copy" && snap.CurrentFilePercent > maxCopyPct)
                            maxCopyPct = snap.CurrentFilePercent;
                        if (snap.CurrentPhase == "verify" && snap.CurrentFilePercent > maxVerifyPct)
                            maxVerifyPct = snap.CurrentFilePercent;
                    },
                    null);
                Assert(dualRes.Succeeded && dualRes.ErrorCount == 0 && dualRes.SecondaryErrorCount == 0,
                    "Expected dual-drive copy + parallel verify to succeed");
                Assert(dualPhases.Contains("copy") && dualPhases.Contains("verify"),
                    "Expected both copy and verify phases in progress snapshots");
                Assert(maxCopyPct <= 50.01 && maxVerifyPct > 50.0,
                    string.Format("Expected weighted phases (copy <= 50%, verify > 50%), got copy={0:0.0} verify={1:0.0}", maxCopyPct, maxVerifyPct));

                // Re-running over identical files should emit dedup phase & skip cleanly
                var dedupPhases = new List<string>();
                var skipRes = perfCopier.Execute(
                    new List<MediaItem> { perfJpg }, perfPriDst, perfSecDst, "copy", "strict", false,
                    perfRules, CancellationToken.None,
                    delegate(CopyProgressSnapshot snap)
                    {
                        if (!string.IsNullOrEmpty(snap.CurrentPhase))
                            dedupPhases.Add(snap.CurrentPhase);
                    },
                    null);
                Assert(skipRes.SkippedCount == 1 && skipRes.ErrorCount == 0 && dedupPhases.Contains("dedup"),
                    "Expected re-ingest over existing identical files to emit dedup phase and skip cleanly");

                // Cancelling mid-dedup hash check must abort immediately without leaving temp files
                using (CancellationTokenSource dedupCts = new CancellationTokenSource())
                {
                    var abortDedupRes = perfCopier.Execute(
                        new List<MediaItem> { perfJpg }, perfPriDst, null, "copy", "strict", false,
                        perfRules, dedupCts.Token,
                        delegate(CopyProgressSnapshot snap)
                        {
                            if (snap.CurrentPhase == "dedup")
                                dedupCts.Cancel();
                        },
                        null);
                    Assert(abortDedupRes.WasAborted, "Expected cancellation during dedup hash check to set WasAborted");
                }

                // Archived card fingerprint store (using isolated PUDDING_SETTINGS_APPDATA)
                string oldAppData = Environment.GetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar);
                string histAppData = Path.Combine(testRoot, "HistAppData");
                Environment.SetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar, histAppData);
                try
                {
                    IngestHistoryStore.RecordBatchArchive(perfScan.Items, perfPriDst, perfSecDst, "copy");
                    CardHistoryMatch exactMatch = IngestHistoryStore.MatchCard(perfScan.Items);
                    Assert(exactMatch.MatchKind == CardMatchKind.Exact && exactMatch.MatchedCount == 2 && exactMatch.NewFileCount == 0,
                        "Expected exact match after recording archived card");
                    Assert(exactMatch.Record != null && string.Equals(exactMatch.Record.TargetProjectDir, perfPriDst, StringComparison.OrdinalIgnoreCase),
                        "Expected matched history record to retain TargetProjectDir");

                    var appendedList = new List<MediaItem>(perfScan.Items);
                    MediaItem newClip = new MediaItem { Category = MediaCategories.NEF, FileName = "DSC_8003.NEF", SizeBytes = 987654 };
                    appendedList.Add(newClip);
                    CardHistoryMatch appendMatch = IngestHistoryStore.MatchCard(appendedList);
                    Assert(appendMatch.MatchKind == CardMatchKind.AppendNewFiles && appendMatch.MatchedCount == 2 && appendMatch.NewFileCount == 1,
                        "Expected AppendNewFiles match when one new clip is added on same card");
                    Assert(appendMatch.NewItems != null && appendMatch.NewItems.Count == 1 && ReferenceEquals(appendMatch.NewItems[0], newClip),
                        "Expected AppendNewFiles match to expose exact new MediaItem instance for one-click selection");

                    // Same filename + same size but different timestamp must NOT false-exact-match under v2 fingerprint
                    var diffTimeList = new List<MediaItem>();
                    foreach (MediaItem orig in perfScan.Items)
                    {
                        diffTimeList.Add(new MediaItem
                        {
                            Category = orig.Category,
                            FileName = orig.FileName,
                            SizeBytes = orig.SizeBytes,
                            ModifiedUnixSeconds = orig.ModifiedUnixSeconds + 7200.0
                        });
                    }
                    CardHistoryMatch diffTimeMatch = IngestHistoryStore.MatchCard(diffTimeList);
                    Assert(diffTimeMatch.MatchKind == CardMatchKind.None,
                        "Expected different ModifiedUnixSeconds to avoid false match under v2 fingerprint");
                }
                finally
                {
                    Environment.SetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar, oldAppData);
                }

                Console.WriteLine("[21] Testing Cross-Directory Stem Isolation, Dual-Camera Sequence Isolation & EffectiveTotalBytes...");
                string isoRoot = Path.Combine(testRoot, "iso_card");
                string dcim100 = Path.Combine(isoRoot, "DCIM", "100NCZ_8");
                string dcim101 = Path.Combine(isoRoot, "DCIM", "101NCZ_8");
                string mixedCam = Path.Combine(isoRoot, "MixedCam");
                string sepNevDir = Path.Combine(isoRoot, "NEV");
                string sepNevProxyDir = Path.Combine(sepNevDir, "Proxy");
                Directory.CreateDirectory(dcim100);
                Directory.CreateDirectory(dcim101);
                Directory.CreateDirectory(mixedCam);
                Directory.CreateDirectory(sepNevProxyDir);

                // 100NCZ_8: DSC_0001.NEF (10:00, ★5) + DSC_0001.JPG + DSC_0001.WAV + CLIP_001.NEV + CLIP_001.MP4 (Proxy) + DSC_0050/51 FocusShift
                byte[] nef100 = BuildTestTiffExifWithRating("NIKON Z 8", "NIKKOR Z 24-70mm", 50, 28, 10, 1, 500, 100, 5);
                File.WriteAllBytes(Path.Combine(dcim100, "DSC_0001.NEF"), nef100);
                File.WriteAllBytes(Path.Combine(dcim100, "DSC_0001.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 1, 1, 1, 1 });
                byte[] wav100Bytes = Encoding.ASCII.GetBytes("RIFF1234WAVEvoice100");
                File.WriteAllBytes(Path.Combine(dcim100, "DSC_0001.WAV"), wav100Bytes);
                File.WriteAllBytes(Path.Combine(dcim100, "CLIP_001.NEV"), MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(Path.Combine(dcim100, "CLIP_001.MP4"), MakeSyntheticMov("hvc1", false, false));
                for (int bi = 0; bi < 2; bi++)
                {
                    File.WriteAllBytes(Path.Combine(dcim100, string.Format("DSC_005{0}.NEF", bi)),
                        MakeMinimalTiffWithExifAndMakerNote("2026:11:15 10:10:0" + bi, "FSHIFT", 0x0024, false, 0, null, null));
                }

                // 101NCZ_8: DSC_0001.NEF (15:00, ★1) + DSC_0001.JPG + CLIP_001.MP4 (standalone H265!) + DSC_0050/51 FocusShift (same filenames!)
                byte[] nef101 = BuildTestTiffExifWithRating("NIKON Z 8", "NIKKOR Z 70-200mm", 135, 28, 10, 1, 1000, 400, 1);
                File.WriteAllBytes(Path.Combine(dcim101, "DSC_0001.NEF"), nef101);
                File.WriteAllBytes(Path.Combine(dcim101, "DSC_0001.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 2, 2, 2, 2 });
                File.WriteAllBytes(Path.Combine(dcim101, "CLIP_001.MP4"), MakeSyntheticMov("hvc1", false, false));
                for (int bi = 0; bi < 2; bi++)
                {
                    File.WriteAllBytes(Path.Combine(dcim101, string.Format("DSC_005{0}.NEF", bi)),
                        MakeMinimalTiffWithExifAndMakerNote("2026:11:15 15:10:0" + bi, "FSHIFT", 0x0024, false, 0, null, null));
                }

                // Separated NEV + NEV\Proxy\ must still pair cleanly
                File.WriteAllBytes(Path.Combine(sepNevDir, "CLIP_999.NEV"), MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(Path.Combine(sepNevProxyDir, "CLIP_999.MP4"), MakeSyntheticMov("avc1", false, false));

                // Dual cameras (Z 8 vs Z 9) shooting FocusShift stacks at exact same timestamp in same directory -> must NOT merge group
                byte[] fshiftTail = Encoding.ASCII.GetBytes("FocusShift");
                for (int bi = 1; bi <= 2; bi++)
                {
                    File.WriteAllBytes(Path.Combine(mixedCam, string.Format("Z8_00{0}.NEF", bi)),
                        ConcatBytes(BuildTestTiffExifWithRating("NIKON Z 8", "35mm", 35, 18, 10, 1, 250, 200, 0), fshiftTail));
                    File.WriteAllBytes(Path.Combine(mixedCam, string.Format("Z9_00{0}.NEF", bi)),
                        ConcatBytes(BuildTestTiffExifWithRating("NIKON Z 9", "85mm", 85, 12, 10, 1, 250, 200, 0), fshiftTail));
                }

                ScanResult isoScan = MediaScanner.Scan(isoRoot, new IngestRules { GroupFocusShift = true }, CancellationToken.None);
                MediaItem jpg100 = isoScan.Items.First(x => x.SourcePath.IndexOf("100NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0001.JPG");
                MediaItem jpg101 = isoScan.Items.First(x => x.SourcePath.IndexOf("101NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0001.JPG");
                Assert(jpg100.Subcategory == "Paired" && jpg100.StarRating == 5, "100NCZ_8 JPG must inherit ★5 from 100NCZ_8 NEF");
                Assert(jpg101.Subcategory == "Paired" && jpg101.StarRating == 1, "101NCZ_8 JPG must inherit ★1 from 101NCZ_8 NEF (no cross-folder overwrite)");

                MediaItem mp4In100 = isoScan.Items.First(x => x.SourcePath.IndexOf("100NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "CLIP_001.MP4");
                MediaItem mp4In101 = isoScan.Items.First(x => x.SourcePath.IndexOf("101NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "CLIP_001.MP4");
                MediaItem mp4InProxy = isoScan.Items.First(x => x.FileName == "CLIP_999.MP4");
                Assert(mp4In100.Category == MediaCategories.NEV && mp4In100.Subcategory == "Proxy", "100NCZ_8 CLIP_001.MP4 must pair as NEV Proxy");
                Assert(mp4In101.Category == MediaCategories.H265 && mp4In101.Subcategory == "Video", "101NCZ_8 CLIP_001.MP4 without sibling NEV must stay H265 Video");
                Assert(mp4InProxy.Category == MediaCategories.NEV && mp4InProxy.Subcategory == "Proxy", "NEV\\Proxy\\CLIP_999.MP4 must pair with parent NEV");

                MediaItem fs100 = isoScan.Items.First(x => x.SourcePath.IndexOf("100NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0050.NEF");
                MediaItem fs101 = isoScan.Items.First(x => x.SourcePath.IndexOf("101NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0050.NEF");
                Assert(!string.IsNullOrEmpty(fs100.GroupId) && !string.IsNullOrEmpty(fs101.GroupId) &&
                    !string.Equals(fs100.GroupId, fs101.GroupId, StringComparison.OrdinalIgnoreCase),
                    "Same-stem FocusShift sequences across different folders must get distinct GroupIds");

                MediaItem z8Item = isoScan.Items.First(x => x.FileName == "Z8_001.NEF");
                MediaItem z9Item = isoScan.Items.First(x => x.FileName == "Z9_001.NEF");
                Assert(z8Item.GroupId == "Z8_001_2P" && z9Item.GroupId == "Z9_001_2P",
                    "Dual cameras at identical timestamp must be isolated into separate sequence groups");

                MediaItem nef100Item = isoScan.Items.First(x => x.SourcePath.IndexOf("100NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0001.NEF");
                Assert(nef100Item.EffectiveTotalBytes == nef100.Length + wav100Bytes.Length,
                    "EffectiveTotalBytes must include paired WAV voice memo size");

                Console.WriteLine("[22] Testing Double-Buffered Parallel Dual-Disk Copy (>16MB multi-chunk) & FailedItems Retry...");
                string parSrc = Path.Combine(testRoot, "par_src");
                string parPri = Path.Combine(testRoot, "par_pri");
                string parSec = Path.Combine(testRoot, "par_sec");
                Directory.CreateDirectory(parSrc);
                byte[] parBigPayload = new byte[18 * 1024 * 1024 + 137];
                for (int bi = 0; bi < parBigPayload.Length; bi += 4093)
                    parBigPayload[bi] = (byte)((bi * 31 + 17) & 0xFF);
                string bigFile = Path.Combine(parSrc, "BIG_RAW.NEV");
                File.WriteAllBytes(bigFile, parBigPayload);
                string smallFile = Path.Combine(parSrc, "SMALL_CLIP.JPG");
                File.WriteAllBytes(smallFile, new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 9, 8, 7, 6 });

                string expectedBigSha = SafeCopier.ComputeSha256(bigFile, CancellationToken.None);
                ScanResult parScan = MediaScanner.Scan(parSrc, new IngestRules(), CancellationToken.None);
                SafeCopier parCopier = new SafeCopier();
                CopyExecutionResult parRes = parCopier.Execute(parScan.Items, parPri, parSec, "copy", "strict", false, new IngestRules(), CancellationToken.None, null, null);
                Assert(parRes.Succeeded && parRes.SuccessCount == 2 && parRes.FailedItems.Count == 0,
                    "Multi-chunk parallel dual-disk copy failed");
                string priBigDst = Path.Combine(parPri, "NEV", "BIG_RAW.NEV");
                string secBigDst = Path.Combine(parSec, "NEV", "BIG_RAW.NEV");
                Assert(SafeCopier.ComputeSha256(priBigDst, CancellationToken.None) == expectedBigSha &&
                       SafeCopier.ComputeSha256(secBigDst, CancellationToken.None) == expectedBigSha,
                    "Parallel dual-disk copy SHA-256 mismatch");
                Assert(!File.Exists(priBigDst + SafeCopier.TempPartSuffix) && !File.Exists(secBigDst + SafeCopier.TempPartSuffix),
                    "Residual .nxpart found after parallel dual-disk copy");

                // Simulate secondary failure for 1 item via blocking directory at exact .nxpart path -> verify FailedItems + retry-only recovery
                string retryPri = Path.Combine(testRoot, "retry_pri");
                string retrySec = Path.Combine(testRoot, "retry_sec");
                string blockerDir = Path.Combine(retrySec, "JPG", "SMALL_CLIP.JPG" + SafeCopier.TempPartSuffix);
                Directory.CreateDirectory(blockerDir);
                CopyExecutionResult errRes = parCopier.Execute(parScan.Items, retryPri, retrySec, "copy", "buffered", false, new IngestRules(), CancellationToken.None, null, null);
                Assert(!errRes.Succeeded && errRes.SecondaryErrorCount == 1 && errRes.FailedItems.Count == 1,
                    "Expected FailedItems to capture the exact 1 failed item");
                Assert(errRes.FailedItems[0].FileName == "SMALL_CLIP.JPG" && errRes.FailedItems[0].HasCopyError,
                    "Expected SMALL_CLIP.JPG to be flagged HasCopyError=true");
                Assert(!parScan.Items.First(x => x.FileName == "BIG_RAW.NEV").HasCopyError,
                    "Expected BIG_RAW.NEV to remain HasCopyError=false");

                Directory.Delete(blockerDir, true);
                CopyExecutionResult retryOnlyRes = parCopier.Execute(errRes.FailedItems, retryPri, retrySec, "copy", "buffered", false, new IngestRules(), CancellationToken.None, null, null);
                Assert(retryOnlyRes.Succeeded && retryOnlyRes.FailedItems.Count == 0 && !errRes.FailedItems[0].HasCopyError,
                    "Retry-only execution should recover failed item and clear HasCopyError");
                Assert(File.Exists(Path.Combine(retrySec, "JPG", "SMALL_CLIP.JPG")),
                    "Retried item missing on secondary disk after recovery");

                Console.WriteLine("[23] Testing Thumbnail Disk Cache Stats, LastWriteTimeUtc Prune & Clear...");
                string mockCache = Path.Combine(testRoot, "MockThumbCache");
                Directory.CreateDirectory(mockCache);
                DateTime baseUtc = DateTime.UtcNow.AddMinutes(-30);
                for (int ci = 0; ci < 10; ci++)
                {
                    string f = Path.Combine(mockCache, string.Format("thumb_{0:D2}.jpg", ci));
                    File.WriteAllBytes(f, new byte[128 + ci * 10]);
                    File.SetLastWriteTimeUtc(f, baseUtc.AddSeconds(ci * 10));
                }
                int cCount;
                long cBytes;
                IngestThumbnailService.GetCacheStatsForDirectory(mockCache, out cCount, out cBytes);
                Assert(cCount == 10 && cBytes > 1280, "Thumbnail cache stats mismatch");
                int pruned = IngestThumbnailService.PruneCacheDirectory(mockCache, 8, 5);
                Assert(pruned == 5, "Expected prune to delete 5 oldest files, deleted " + pruned);
                Assert(!File.Exists(Path.Combine(mockCache, "thumb_00.jpg")) && !File.Exists(Path.Combine(mockCache, "thumb_04.jpg")),
                    "Oldest cache files by LastWriteTimeUtc should be evicted first");
                Assert(File.Exists(Path.Combine(mockCache, "thumb_05.jpg")) && File.Exists(Path.Combine(mockCache, "thumb_09.jpg")),
                    "Newest cache files should be retained after prune");
                long freedBytes;
                int cleared = IngestThumbnailService.ClearDiskCacheDirectory(mockCache, out freedBytes);
                Assert(cleared == 5 && freedBytes > 0, "ClearDiskCacheDirectory should remove remaining 5 files");
                IngestThumbnailService.GetCacheStatsForDirectory(mockCache, out cCount, out cBytes);
                Assert(cCount == 0 && cBytes == 0, "Cache stats should be zero after clear");

                Console.WriteLine("[24] Testing Paired Selection Sync (NEF<->JPG, RAW<->Proxy, Cross-Folder Isolation)...");
                Dictionary<string, List<MediaItem>> pairIdx = MediaScanner.BuildPairedGroupIndex(isoScan.Items);
                MediaItem nef101Item = isoScan.Items.First(x => x.SourcePath.IndexOf("101NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "DSC_0001.NEF");
                MediaItem nev100Item = isoScan.Items.First(x => x.SourcePath.IndexOf("100NCZ_8", StringComparison.OrdinalIgnoreCase) >= 0 && x.FileName == "CLIP_001.NEV");
                MediaItem nev999Item = isoScan.Items.First(x => x.FileName == "CLIP_999.NEV");

                // syncPaired=false must not alter sibling
                MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, nef100Item, false, false);
                Assert(!nef100Item.IsSelected && jpg100.IsSelected, "When syncPaired=false, paired JPG must remain untouched");
                MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, nef100Item, true, false);

                // syncPaired=true must sync ONLY same-folder sibling, never cross-folder same-name item
                int syncedOff = MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, nef100Item, false, true);
                Assert(syncedOff == 1 && !nef100Item.IsSelected && !jpg100.IsSelected && nef101Item.IsSelected && jpg101.IsSelected,
                    "Paired selection sync must sync 100NCZ_8 JPG without touching 101NCZ_8 pair");

                // Reverse direction: JPG -> NEF
                int syncedOn = MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, jpg100, true, true);
                Assert(syncedOn == 1 && nef100Item.IsSelected && jpg100.IsSelected,
                    "Reverse paired selection sync (JPG -> NEF) failed");

                // Video NEV <-> Proxy (same dir & separated NEV\Proxy\) without touching unrelated 101NCZ_8 H265 MP4
                int vidOff = MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, nev100Item, false, true);
                Assert(vidOff == 1 && !nev100Item.IsSelected && !mp4In100.IsSelected && mp4In101.IsSelected,
                    "NEV <-> Proxy sync must only sync paired proxy, not unrelated H265 MP4 in another folder");
                int sepProxyOff = MediaScanner.ApplySelectionWithPairing(isoScan.Items, pairIdx, mp4InProxy, false, true);
                Assert(sepProxyOff == 1 && !mp4InProxy.IsSelected && !nev999Item.IsSelected,
                    "Separated NEV\\Proxy\\ MP4 reverse sync to parent NEV failed");

                Console.WriteLine("[25] Testing Hot-Plug New Card Detection & Settings Defaults/Persistence...");
                List<DriveSourceInfo> prevDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = "C:\\", IsRemovable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = "D:\\", IsRemovable = false, HasNikonMedia = false }
                };
                List<DriveSourceInfo> curDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = "C:\\", IsRemovable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = "D:\\", IsRemovable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = "E:\\", IsRemovable = false, HasNikonMedia = false }, // fixed non-camera disk -> ignore
                    new DriveSourceInfo { Path = "F:\\", IsRemovable = true, HasNikonMedia = false },  // generic removable card -> detect
                    new DriveSourceInfo { Path = "G:\\", IsRemovable = false, HasNikonMedia = true }   // fixed CFexpress reader with DCIM -> detect & prioritize #1
                };
                List<DriveSourceInfo> detected = DriveService.DetectNewlyInsertedRemovableDrives(prevDrives, curDrives);
                Assert(detected.Count == 2 && detected[0].Path == "G:\\" && detected[1].Path == "F:\\",
                    "Hot-plug detector must prioritize camera media drive G:\\ over generic F:\\ and ignore plain fixed E:\\");

                string legacyV3Path = Path.Combine(testRoot, "legacy_v3_settings.json");
                File.WriteAllText(legacyV3Path, "{\"SettingsVersion\":3,\"DarkTheme\":true,\"PreventSystemSleep\":true,\"ExportMhlCsv\":true}");
                IngestSettings loadedLegacy = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyV3Path);
                Assert(loadedLegacy.PromptOnNewCardInserted && !loadedLegacy.SyncPairedSelection,
                    "Legacy v3 settings should default PromptOnNewCardInserted=true and SyncPairedSelection=false");
                loadedLegacy.PromptOnNewCardInserted = false;
                loadedLegacy.SyncPairedSelection = true;
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedLegacy, legacyV3Path);
                IngestSettings reloaded = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyV3Path);
                Assert(!reloaded.PromptOnNewCardInserted && reloaded.SyncPairedSelection,
                    "PromptOnNewCardInserted=false and SyncPairedSelection=true must persist across reload");

                Console.WriteLine("[26] Testing Shift-Range Anchor Decoupling from Keyboard Focus & Target State Direction...");
                List<MediaItem> rangeItems = new List<MediaItem>();
                for (int ri = 0; ri < 6; ri++)
                {
                    rangeItems.Add(new MediaItem
                    {
                        Category = MediaCategories.NEF,
                        FileName = string.Format("DSC_{0:D4}.NEF", ri + 1),
                        IsSelected = true
                    });
                }
                // Scenario 1: User unchecks #0 (anchor=#0, targetState=false), moves keyboard focus to #1, then Shift+clicks #4.
                // Must uncheck #0..#4 (NOT start at #1, and NOT invert targetState back to true!).
                rangeItems[0].IsSelected = false;
                int rStart, rEnd;
                bool rDesired;
                bool resolved = MediaScanner.ResolveShiftRangeSelection(
                    rangeItems, rangeItems[0], false, rangeItems[1], rangeItems[4],
                    out rStart, out rEnd, out rDesired);
                Assert(resolved && rStart == 0 && rEnd == 4 && !rDesired,
                    "Shift-range with explicit uncheck anchor must span 0..4 with desiredSelected=false even after focus moved to #1");

                // Scenario 2: User checks #0 back (anchor=#0, targetState=true), then Shift+clicks #3 -> span 0..3 with true
                rangeItems[0].IsSelected = true;
                resolved = MediaScanner.ResolveShiftRangeSelection(
                    rangeItems, rangeItems[0], true, rangeItems[5], rangeItems[3],
                    out rStart, out rEnd, out rDesired);
                Assert(resolved && rStart == 0 && rEnd == 3 && rDesired,
                    "Shift-range with explicit check anchor must span 0..3 with desiredSelected=true");

                // Scenario 3: No prior selection anchor (only focused #2), Shift+clicks #4 (even when #4 is already checked)
                // Must select (true) across 2..4 instead of unexpectedly unchecking!
                resolved = MediaScanner.ResolveShiftRangeSelection(
                    rangeItems, null, true, rangeItems[2], rangeItems[4],
                    out rStart, out rEnd, out rDesired);
                Assert(resolved && rStart == 2 && rEnd == 4 && rDesired,
                    "Shift-range without prior uncheck anchor must fall back to focused item #2..#4 and select (true), never unexpectedly uncheck");

                Console.WriteLine("[27] Testing ThemeCatalog.BlendHex Soft Accent Border Derivation...");
                string softLightBlue = PuddingIngest.Core.ThemeCatalog.BlendHex("#EBF3F4F6", "#FF0067C0", 0.35);
                Assert(softLightBlue.Length == 9 && softLightBlue.StartsWith("#FF"),
                    "Light soft accent border must be a 100% opaque #FFRRGGBB hex: " + softLightBlue);
                System.Drawing.Color cSoftLight = PuddingIngest.Core.ThemeCatalog.ParseDrawingColor(softLightBlue, System.Drawing.Color.Black);
                Assert(cSoftLight.R > 120 && cSoftLight.R < 190 && cSoftLight.B > 210,
                    "Light Cobalt 35% blend should sit softly between light window bg and Cobalt blue: " + softLightBlue);

                string softDarkNikon = PuddingIngest.Core.ThemeCatalog.BlendHex("#DF1B1C1E", "#FFFBBF24", 0.38);
                Assert(softDarkNikon.Length == 9 && softDarkNikon.StartsWith("#FF"),
                    "Dark soft accent border must be a 100% opaque #FFRRGGBB hex: " + softDarkNikon);
                System.Drawing.Color cSoftDark = PuddingIngest.Core.ThemeCatalog.ParseDrawingColor(softDarkNikon, System.Drawing.Color.Black);
                Assert(cSoftDark.R > 90 && cSoftDark.R < 150 && cSoftDark.G > 70 && cSoftDark.G < 120 && cSoftDark.B < 50,
                    "Dark Nikon Amber 38% blend should be a calm warm bronze/amber border: " + softDarkNikon);

                Assert(PuddingIngest.Core.ThemeCatalog.BlendHex("#FF102030", "#FFAABBCC", 0.0) == "#FF102030", "BlendHex alpha=0 must return base");
                Assert(PuddingIngest.Core.ThemeCatalog.BlendHex("#FF102030", "#FFAABBCC", 1.0) == "#FFAABBCC", "BlendHex alpha=1 must return overlay");

                Console.WriteLine("[28] Testing Win10/Win11 Build Detection, Dark TitleBar Attr & Opaque Mica Fallback...");
                Assert(!PuddingIngest.Core.Win11Backdrop.IsMicaSupportedBuild(10, 19045), "Win10 22H2 (19045) must not enable Win11 Mica");
                Assert(!PuddingIngest.Core.Win11Backdrop.IsMicaSupportedBuild(10, 22000), "Win11 21H2 (22000) lacks DWMWA_SYSTEMBACKDROP_TYPE");
                Assert(PuddingIngest.Core.Win11Backdrop.IsMicaSupportedBuild(10, 22621), "Win11 22H2 (22621) must support Mica");
                Assert(PuddingIngest.Core.Win11Backdrop.IsMicaSupportedBuild(10, 26100), "Win11 24H2 (26100) must support Mica");
                Assert(PuddingIngest.Core.Win11Backdrop.ResolveDarkModeDwmAttribute(10, 17763) == 0, "Win10 1809 has no dark title bar attr");
                Assert(PuddingIngest.Core.Win11Backdrop.ResolveDarkModeDwmAttribute(10, 18363) == 19, "Win10 1909 must use DWM attr 19");
                Assert(PuddingIngest.Core.Win11Backdrop.ResolveDarkModeDwmAttribute(10, 19041) == 20, "Win10 2004+ must use DWM attr 20");
                Assert(PuddingIngest.Core.Win11Backdrop.ResolveDarkModeDwmAttribute(10, 22621) == 20, "Win11 must use DWM attr 20");

                PuddingIngest.Core.ResolvedSurfacePalette win10Dark = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "mica", null, false);
                Assert(!win10Dark.UsesMica && win10Dark.WindowBgHex.StartsWith("#FF") && win10Dark.SurfaceLayerHex.StartsWith("#FF")
                    && win10Dark.CardBgHex.StartsWith("#FF") && win10Dark.CardHoverHex.StartsWith("#FF") && win10Dark.InputBgHex.StartsWith("#FF"),
                    "Win10 dark mica fallback must flatten all translucent layers to opaque #FFRRGGBB");
                PuddingIngest.Core.ResolvedSurfacePalette win10Light = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "mica", null, false);
                Assert(!win10Light.UsesMica && win10Light.WindowBgHex.StartsWith("#FF") && win10Light.SurfaceLayerHex.StartsWith("#FF")
                    && win10Light.CardBgHex.StartsWith("#FF") && win10Light.CardHoverHex.StartsWith("#FF") && win10Light.InputBgHex.StartsWith("#FF"),
                    "Win10 light mica fallback must flatten all translucent layers to opaque #FFRRGGBB");
                PuddingIngest.Core.ResolvedSurfacePalette win11Mica = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "mica", null, true);
                Assert(win11Mica.UsesMica && !win11Mica.UsesMicaAlt && !win11Mica.UsesAcrylic && win11Mica.BackdropKind == PuddingIngest.Core.WindowBackdropKind.Mica && !win11Mica.WindowBgHex.StartsWith("#FF"),
                    "Win11 22H2+ mica must preserve translucent backdrop hex and Mica backdrop kind");
                Assert(PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.None, true) == 1
                    && PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.Mica, true) == 2
                    && PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.Acrylic, true) == 3
                    && PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.MicaAlt, true) == 4
                    && PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.MicaAlt, false) == 1
                    && PuddingIngest.Core.Win11Backdrop.ResolveBackdropDwmValue(PuddingIngest.Core.WindowBackdropKind.Acrylic, false) == 1,
                    "DWM system backdrop type mapping mismatch for None/Mica/Acrylic/MicaAlt");
                PuddingIngest.Core.ResolvedSurfacePalette win10GlassDark = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "glass", null, false);
                Assert(!win10GlassDark.UsesMicaAlt && !win10GlassDark.UsesAcrylic && win10GlassDark.IsLiquidGlass && win10GlassDark.BackdropKind == PuddingIngest.Core.WindowBackdropKind.None
                    && win10GlassDark.WindowBgHex.StartsWith("#FF") && win10GlassDark.SurfaceLayerHex.StartsWith("#FF")
                    && win10GlassDark.CardBgHex.StartsWith("#FF") && win10GlassDark.CardHoverHex.StartsWith("#FF")
                    && win10GlassDark.PopupBgHex.StartsWith("#FF") && win10GlassDark.InputBgHex.StartsWith("#FF"),
                    "Win10 dark Liquid Glass fallback must flatten all translucent layers to opaque #FFRRGGBB");
                PuddingIngest.Core.ResolvedSurfacePalette win10GlassLight = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "glass", null, false);
                Assert(!win10GlassLight.UsesMicaAlt && !win10GlassLight.UsesAcrylic && win10GlassLight.IsLiquidGlass && win10GlassLight.BackdropKind == PuddingIngest.Core.WindowBackdropKind.None
                    && win10GlassLight.WindowBgHex.StartsWith("#FF") && win10GlassLight.SurfaceLayerHex.StartsWith("#FF")
                    && win10GlassLight.CardBgHex.StartsWith("#FF") && win10GlassLight.CardHoverHex.StartsWith("#FF")
                    && win10GlassLight.PopupBgHex.StartsWith("#FF") && win10GlassLight.InputBgHex.StartsWith("#FF"),
                    "Win10 light Liquid Glass fallback must flatten all translucent layers to opaque #FFRRGGBB");
                PuddingIngest.Core.ResolvedSurfacePalette win11Glass = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "glass", null, true);
                Assert(win11Glass.UsesMicaAlt && !win11Glass.UsesMica && !win11Glass.UsesAcrylic && win11Glass.IsLiquidGlass
                    && win11Glass.BackdropKind == PuddingIngest.Core.WindowBackdropKind.MicaAlt && !win11Glass.WindowBgHex.StartsWith("#FF"),
                    "Win11 22H2+ Liquid Glass must preserve translucent backdrop hex and request MicaAlt (DWMSBT_TABBEDWINDOW)");
                PuddingIngest.Core.ResolvedSurfacePalette win10PuddingDark = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "pudding", null, false);
                Assert(!win10PuddingDark.UsesMicaAlt && !win10PuddingDark.UsesAcrylic && win10PuddingDark.IsFrostedPudding && win10PuddingDark.BackdropKind == PuddingIngest.Core.WindowBackdropKind.None
                    && win10PuddingDark.WindowBgHex.StartsWith("#FF") && win10PuddingDark.CardBgHex.StartsWith("#FF") && win10PuddingDark.PopupBgHex.StartsWith("#FF"),
                    "Win10 dark Caramel Pudding fallback must flatten translucent layers to opaque #FFRRGGBB");
                PuddingIngest.Core.ResolvedSurfacePalette win11PuddingLight = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(false, "pudding", null, true);
                Assert(win11PuddingLight.UsesMicaAlt && !win11PuddingLight.UsesMica && !win11PuddingLight.UsesAcrylic && win11PuddingLight.IsFrostedPudding && win11PuddingLight.DisplayLabel == "奶油布丁"
                    && win11PuddingLight.BackdropKind == PuddingIngest.Core.WindowBackdropKind.MicaAlt && !win11PuddingLight.WindowBgHex.StartsWith("#FF"),
                    "Win11 22H2+ Cream Pudding must preserve translucent backdrop hex and request MicaAlt (DWMSBT_TABBEDWINDOW)");
                PuddingIngest.Core.ResolvedSurfacePalette win11PuddingDark = PuddingIngest.Core.ThemeCatalog.ResolveSurfacePalette(true, "pudding", null, true);
                Assert(win11PuddingDark.UsesMicaAlt && !win11PuddingDark.UsesMica && !win11PuddingDark.UsesAcrylic && win11PuddingDark.IsFrostedPudding && win11PuddingDark.DisplayLabel == "焦糖布丁"
                    && win11PuddingDark.BackdropKind == PuddingIngest.Core.WindowBackdropKind.MicaAlt && !win11PuddingDark.WindowBgHex.StartsWith("#FF"),
                    "Win11 22H2+ Caramel Pudding must preserve translucent backdrop hex and request MicaAlt (DWMSBT_TABBEDWINDOW)");

                Console.WriteLine("[29] Testing Flat NEF Root, 2-Level Special Toggle Routing & Separate JPG/HIF Categories...");
                string hifSplitDir = Path.Combine(testRoot, "hif_split_card");
                Directory.CreateDirectory(hifSplitDir);
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7001.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 10:00:00", null, 0, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7001.HIF"), new byte[] { 0, 0, 0, 12, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c' });
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7002.HIF"), new byte[] { 0, 0, 0, 12, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c' });
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7003.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7010.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 10:01:00", null, 0, true, 4, null, null));
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7011.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 10:01:02", null, 0, true, 4, null, null));
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7020.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 10:02:00", "FSHIFT", 0, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7021.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 10:02:01", "FSHIFT", 0, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(hifSplitDir, "DSC_7020.HIF"), new byte[] { 0, 0, 0, 12, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c' });

                IngestRules allOffRules = new IngestRules();
                ScanResult hifSr = MediaScanner.Scan(hifSplitDir, allOffRules, CancellationToken.None);
                Assert(hifSr.Stats[MediaCategories.JPG].Count == 1, "Expected 1 JPG item, got " + hifSr.Stats[MediaCategories.JPG].Count);
                Assert(hifSr.Stats[MediaCategories.HIF].Count == 3, "Expected 3 HIF items, got " + hifSr.Stats[MediaCategories.HIF].Count);
                Assert(hifSr.Stats[MediaCategories.HIF].SubCounts["Paired"] == 2, "Expected 2 Paired HIF items");
                Assert(hifSr.Stats[MediaCategories.HIF].SubCounts["Solo"] == 1, "Expected 1 Solo HIF item");

                MediaItem psOff = hifSr.Items.First(x => x.FileName == "DSC_7010.NEF");
                MediaItem fsOff = hifSr.Items.First(x => x.FileName == "DSC_7020.NEF");
                MediaItem hifPairedStd = hifSr.Items.First(x => x.FileName == "DSC_7001.HIF");
                MediaItem hifPairedFs = hifSr.Items.First(x => x.FileName == "DSC_7020.HIF");
                MediaItem hifSolo = hifSr.Items.First(x => x.FileName == "DSC_7002.HIF");
                MediaItem jpgSolo = hifSr.Items.First(x => x.FileName == "DSC_7003.JPG");

                // All 2-level switches OFF -> PixelShift, FocusShift, and Standard NEFs all flatten directly into NEF\
                Assert(psOff.GetTargetRelativePath(allOffRules) == Path.Combine("NEF", "DSC_7010.NEF"),
                    "PixelShift with toggle OFF must go to NEF\\ root, got: " + psOff.GetTargetRelativePath(allOffRules));
                Assert(fsOff.GetTargetRelativePath(allOffRules) == Path.Combine("NEF", "DSC_7020.NEF"),
                    "FocusShift with toggle OFF must go to NEF\\ root, got: " + fsOff.GetTargetRelativePath(allOffRules));
                Assert(hifSolo.GetTargetRelativePath(allOffRules) == Path.Combine("HIF", "DSC_7002.HIF"),
                    "Solo HIF must go to HIF\\ root, got: " + hifSolo.GetTargetRelativePath(allOffRules));
                Assert(jpgSolo.GetTargetRelativePath(allOffRules) == Path.Combine("JPG", "DSC_7003.JPG"),
                    "Solo JPG must go to JPG\\ root, got: " + jpgSolo.GetTargetRelativePath(allOffRules));

                // Switches ON + MergeRawJpg ON -> paired HIF follows NEF\ and NEF\FocusShift\DSC_7020_2P\, solo HIF stays in HIF\
                IngestRules allOnRules = new IngestRules { GroupPixelShift = true, GroupFocusShift = true, MergeRawJpg = true };
                Assert(psOff.GetTargetRelativePath(allOnRules) == Path.Combine("NEF", Path.Combine("PixelShift", Path.Combine("DSC_7010_2P", "DSC_7010.NEF"))),
                    "PixelShift with toggle ON must group under NEF\\PixelShift\\DSC_7010_2P\\");
                Assert(hifPairedStd.GetTargetRelativePath(allOnRules) == Path.Combine("NEF", "DSC_7001.HIF"),
                    "Paired Standard HIF with MergeRawJpg=true must merge into NEF\\ root");
                Assert(hifPairedFs.GetTargetRelativePath(allOnRules) == Path.Combine("NEF", Path.Combine("FocusShift", Path.Combine("DSC_7020_2P", "DSC_7020.HIF"))),
                    "Paired FocusShift HIF with MergeRawJpg=true must merge into NEF\\FocusShift\\DSC_7020_2P\\");
                Assert(hifSolo.GetTargetRelativePath(allOnRules) == Path.Combine("HIF", "DSC_7002.HIF"),
                    "Solo HIF must remain under HIF\\ even when MergeRawJpg=true");

                // Paired selection sync must work seamlessly between NEF <-> HIF
                Dictionary<string, List<MediaItem>> hifPairIdx = MediaScanner.BuildPairedGroupIndex(hifSr.Items);
                MediaItem nef7001 = hifSr.Items.First(x => x.FileName == "DSC_7001.NEF");
                MediaScanner.ApplySelectionWithPairing(hifSr.Items, hifPairIdx, nef7001, false, true);
                Assert(!nef7001.IsSelected && !hifPairedStd.IsSelected, "NEF -> HIF paired uncheck sync failed");
                MediaScanner.ApplySelectionWithPairing(hifSr.Items, hifPairIdx, hifPairedStd, true, true);
                Assert(nef7001.IsSelected && hifPairedStd.IsSelected, "HIF -> NEF paired check sync failed");

                Console.WriteLine("[30] Testing Safe Cut KeepProtectedOnCut option (preserve vs delete ReadOnly originals + paired WAV + JSON persistence)...");
                string lockCutSrc = Path.Combine(testRoot, "lock_cut_src");
                string lockCutOut1 = Path.Combine(testRoot, "lock_cut_out1");
                string lockCutOut2 = Path.Combine(testRoot, "lock_cut_out2");
                Directory.CreateDirectory(lockCutSrc);

                string lockedNefPath = Path.Combine(lockCutSrc, "DSC_8001.NEF");
                string lockedJpgPath = Path.Combine(lockCutSrc, "DSC_8001.JPG");
                string lockedWavPath = Path.Combine(lockCutSrc, "DSC_8001.WAV");
                string normalNefPath = Path.Combine(lockCutSrc, "DSC_8002.NEF");
                File.WriteAllBytes(lockedNefPath, MakeMinimalTiffWithExifAndMakerNote("2026:11:23 09:00:00", null, 0, false, 0, null, null));
                File.WriteAllBytes(lockedJpgPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 7, 8, 9, 10, 0xFF, 0xD9 });
                File.WriteAllBytes(lockedWavPath, Encoding.ASCII.GetBytes("RIFFlockwav1234"));
                File.WriteAllBytes(normalNefPath, MakeMinimalTiffWithExifAndMakerNote("2026:11:23 09:01:00", null, 0, false, 0, null, null));
                File.SetAttributes(lockedNefPath, FileAttributes.ReadOnly);

                IngestRules keepLockRules = new IngestRules { KeepProtectedOnCut = true };
                ScanResult lockScan1 = MediaScanner.Scan(lockCutSrc, keepLockRules, CancellationToken.None);
                MediaItem lockNefItem = lockScan1.Items.First(x => x.FileName == "DSC_8001.NEF");
                MediaItem lockJpgItem = lockScan1.Items.First(x => x.FileName == "DSC_8001.JPG");
                MediaItem normNefItem = lockScan1.Items.First(x => x.FileName == "DSC_8002.NEF");
                Assert(lockNefItem.IsProtected && lockJpgItem.IsProtected && !normNefItem.IsProtected,
                    "Expected ReadOnly NEF and paired JPG to be marked IsProtected=true while normal NEF is false");

                CopyExecutionResult keepRes = copier.Execute(lockScan1.Items, lockCutOut1, "cut", keepLockRules, CancellationToken.None, null, null);
                Assert(keepRes.Succeeded && keepRes.ProtectedKeptCount == 2,
                    "Expected KeepProtectedOnCut=true to succeed and preserve 2 locked items (NEF + paired JPG), got " + keepRes.ProtectedKeptCount);
                Assert(File.Exists(lockedNefPath) && File.Exists(lockedJpgPath) && File.Exists(lockedWavPath),
                    "Locked NEF, paired JPG, and paired WAV must stay intact on source card when KeepProtectedOnCut=true");
                Assert(!File.Exists(normalNefPath),
                    "Unprotected normal NEF must still be removed after SHA-256 verification");
                Assert(File.Exists(Path.Combine(lockCutOut1, "NEF", "DSC_8001.NEF"))
                    && File.Exists(Path.Combine(lockCutOut1, "JPG", "DSC_8001.JPG"))
                    && File.Exists(Path.Combine(lockCutOut1, "NEF", "DSC_8001.WAV"))
                    && File.Exists(Path.Combine(lockCutOut1, "NEF", "DSC_8002.NEF")),
                    "All archived copies must exist on target disk");
                Assert(keepRes.Entries.Any(e => e.Status == "COPIED_LOCKED_KEPT") && keepRes.Entries.Any(e => e.Status == "WAV_LOCKED_KEPT"),
                    "Manifest entries must record COPIED_LOCKED_KEPT and WAV_LOCKED_KEPT");

                // Re-scan remaining locked items and run Safe Cut with KeepProtectedOnCut = false -> must remove ReadOnly originals cleanly
                IngestRules deleteLockRules = new IngestRules { KeepProtectedOnCut = false };
                ScanResult lockScan2 = MediaScanner.Scan(lockCutSrc, deleteLockRules, CancellationToken.None);
                Assert(lockScan2.Items.Count == 2, "Expected 2 remaining locked items on source card");
                CopyExecutionResult delRes = copier.Execute(lockScan2.Items, lockCutOut2, "cut", deleteLockRules, CancellationToken.None, null, null);
                Assert(delRes.Succeeded && delRes.ProtectedKeptCount == 0
                    && !File.Exists(lockedNefPath) && !File.Exists(lockedJpgPath) && !File.Exists(lockedWavPath),
                    "Expected KeepProtectedOnCut=false to remove ReadOnly originals after SHA-256 verification");

                // Settings default & JSON roundtrip for KeepProtectedOnCut (including legacy JSON without the key -> defaults to true)
                IngestSettings defSet30 = IngestSettings.CreateDefault();
                Assert(defSet30.KeepProtectedOnCut && defSet30.ToRules().KeepProtectedOnCut,
                    "Default KeepProtectedOnCut must be true");
                string legacyKeepPath = Path.Combine(testRoot, "legacy_keep_lock.json");
                File.WriteAllText(legacyKeepPath, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings loadedLegacyKeep = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyKeepPath);
                Assert(loadedLegacyKeep.KeepProtectedOnCut, "Legacy settings missing KeepProtectedOnCut must default to true");
                loadedLegacyKeep.KeepProtectedOnCut = false;
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedLegacyKeep, legacyKeepPath);
                Assert(!PuddingIngest.Core.SettingsStore.LoadFromFile(legacyKeepPath).KeepProtectedOnCut,
                    "Explicit KeepProtectedOnCut=false must persist across save/reload");

                Console.WriteLine("[31] Testing Non-Nikon Footage Detection (Other-brand RAWs, EXIF Make, QuickTime ©mak & Zero Nikon False Positives)...");
                string nikonOnlyDir = Path.Combine(testRoot, "nikon_only_card");
                Directory.CreateDirectory(nikonOnlyDir);
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "DSC_9101.NEF"), BuildTestTiffWithMakeModel("NIKON CORPORATION", "NIKON Z 8"));
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "DSC_9101.JPG"), BuildTestJpegWithMakeModel("NIKON CORPORATION", "NIKON Z 8"));
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "DSC_9102.JPG"), BuildTestJpegWithMakeModel("NIKON CORPORATION", "NIKON Z f"));
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "CLIP_910.MOV"), MakeSyntheticMov("apch", false, true)); // Nikon ProRes with NCDT
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "A001_C001.R3D"), Encoding.ASCII.GetBytes("RED2" + new string('Z', 256)));
                File.WriteAllBytes(Path.Combine(nikonOnlyDir, "NIKON_CONV.DNG"), BuildTestTiffWithMakeModel("NIKON CORPORATION", "NIKON Z 8"));
                ScanResult nikonSr = MediaScanner.Scan(nikonOnlyDir, new IngestRules(), CancellationToken.None);
                Assert(nikonSr.NonNikonSummary != null && !nikonSr.NonNikonSummary.HasNonNikonFootage && nikonSr.NonNikonSummary.TotalCount == 0,
                    "Pure Nikon/ZR card (NEF/JPG/ProRes/R3D/Nikon-DNG) must produce zero non-Nikon false positives, got " + nikonSr.NonNikonSummary.TotalCount);

                string mixedCardDir = Path.Combine(testRoot, "mixed_brand_card");
                Directory.CreateDirectory(mixedCardDir);
                File.WriteAllBytes(Path.Combine(mixedCardDir, "DSC_9201.NEF"), BuildTestTiffWithMakeModel("NIKON CORPORATION", "NIKON Z 8"));
                File.WriteAllBytes(Path.Combine(mixedCardDir, "DSC01001.ARW"), new byte[] { 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 });
                File.WriteAllBytes(Path.Combine(mixedCardDir, "IMG_2001.CR3"), Encoding.ASCII.GetBytes("0000ftypcrx "));
                File.WriteAllBytes(Path.Combine(mixedCardDir, "DSCF3001.RAF"), Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW "));
                File.WriteAllBytes(Path.Combine(mixedCardDir, "L1004001.DNG"), BuildTestTiffWithMakeModel("LEICA CAMERA AG", "LEICA Q3"));
                File.WriteAllBytes(Path.Combine(mixedCardDir, "DSC01002.JPG"), BuildTestJpegWithMakeModel("SONY", "ILCE-7RM5"));
                File.WriteAllBytes(Path.Combine(mixedCardDir, "IMG_5001.MOV"), MakeSyntheticMovWithQuickTimeMake("hvc1", "Apple"));
                ScanResult mixedSr = MediaScanner.Scan(mixedCardDir, new IngestRules(), CancellationToken.None);
                Assert(mixedSr.NonNikonSummary != null && mixedSr.NonNikonSummary.HasNonNikonFootage,
                    "Mixed card must detect non-Nikon footage");
                Assert(mixedSr.NonNikonSummary.OtherBrandRawCount == 4,
                    "Expected 4 other-brand RAWs (.ARW/.CR3/.RAF/.DNG), got " + mixedSr.NonNikonSummary.OtherBrandRawCount);
                Assert(mixedSr.NonNikonSummary.NonNikonMediaCount == 2,
                    "Expected 2 non-Nikon standard media items (Sony JPG + Apple MOV), got " + mixedSr.NonNikonSummary.NonNikonMediaCount);
                Assert(mixedSr.NonNikonSummary.TotalCount == 6,
                    "Expected 6 total non-Nikon items, got " + mixedSr.NonNikonSummary.TotalCount);
                Assert(mixedSr.NonNikonSummary.DetectedBrands.Contains("Sony")
                    && mixedSr.NonNikonSummary.DetectedBrands.Contains("Canon")
                    && mixedSr.NonNikonSummary.DetectedBrands.Contains("Fujifilm")
                    && mixedSr.NonNikonSummary.DetectedBrands.Contains("Leica")
                    && mixedSr.NonNikonSummary.DetectedBrands.Contains("Apple"),
                    "Expected Sony/Canon/Fujifilm/Leica/Apple in detected non-Nikon brands: " + mixedSr.NonNikonSummary.FormatBrandSummary());

                Console.WriteLine("[32] Testing Foolproof Preflight Validator (Source/Target Overlap, Primary/Secondary Nesting, FAT32 >4GB & SafeCopier Self-Overwrite Guard)...");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"D:\Card", @"D:\Card") == PathOverlapKind.Equal, "Exact overlap must be Equal");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"D:\Card\", @"d:\card") == PathOverlapKind.Equal, "Case/slash overlap must be Equal");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"E:\", @"E:\2026-11-23_Shoot") == PathOverlapKind.TargetInsideSource, "Target inside root card must be TargetInsideSource");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"D:\Card", @"D:\Card\2026-11-23") == PathOverlapKind.TargetInsideSource, "Target inside source must be TargetInsideSource");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"D:\Out\2026-11-23\NEF", @"D:\Out\2026-11-23") == PathOverlapKind.SourceInsideTarget, "Source inside target must be SourceInsideTarget");
                Assert(IngestPreflightValidator.CheckPathOverlap(@"D:\Card", @"D:\Card2\2026-11-23") == PathOverlapKind.None, "Sibling prefix D:\\Card2 must NOT false-overlap D:\\Card");

                // FAT32 exact boundary: 4,294,967,295 (OK) vs 4,294,967,296 (BLOCKED), plus paired WAV >4GB & exFAT/NTFS pass
                List<MediaItem> fsTestItems = new List<MediaItem>
                {
                    new MediaItem { FileName = "MAX_OK.MOV", SizeBytes = IngestPreflightValidator.Fat32MaxFileBytes },
                    new MediaItem { FileName = "BIG_RAW.NEV", SizeBytes = IngestPreflightValidator.Fat32MaxFileBytes + 1L },
                    new MediaItem { FileName = "SMALL_WITH_HUGE_WAV.NEF", SizeBytes = 50 * 1024 * 1024, PairedVoicePath = @"E:\SMALL_WITH_HUGE_WAV.WAV", PairedVoiceSizeBytes = 5L * GB }
                };
                PreflightCheckReport fat32Rep = IngestPreflightValidator.Evaluate(
                    @"E:\DCIM", @"F:\Footage\2026-11-23", @"G:\Backup\2026-11-23", true, fsTestItems, "FAT32", "exFAT");
                Assert(fat32Rep.HasBlockingError && fat32Rep.HasFileSystemLimitIssue && !fat32Rep.HasPathOverlap,
                    "FAT32 report must block oversized files without false overlap");
                Assert(fat32Rep.PrimaryFsIssue != null && fat32Rep.SecondaryFsIssue == null
                    && fat32Rep.PrimaryFsIssue.OversizedEntries.Count == 2
                    && fat32Rep.PrimaryFsIssue.LargestFileName == "SMALL_WITH_HUGE_WAV.WAV"
                    && fat32Rep.GetUniqueOversizedItems().Count == 2,
                    "FAT32 must catch exact 4GiB boundary + oversized paired WAV while exFAT secondary passes");

                PreflightCheckReport ntfsRep = IngestPreflightValidator.Evaluate(
                    @"E:\DCIM", @"F:\Footage\2026-11-23", @"G:\Backup\2026-11-23", true, fsTestItems, "NTFS", "exFAT");
                Assert(!ntfsRep.HasBlockingError, "NTFS + exFAT must allow >4GB files cleanly");

                PreflightCheckReport secNestRep = IngestPreflightValidator.Evaluate(
                    @"E:\DCIM", @"F:\Footage\2026-11-23", @"F:\Footage\2026-11-23\Mirror", true, fsTestItems, "NTFS", "NTFS");
                Assert(secNestRep.HasBlockingError && secNestRep.PrimarySecondaryOverlap == PathOverlapKind.TargetInsideSource,
                    "Secondary nested inside Primary must be blocked");

                // SafeCopier defense-in-depth: refuse writing a file onto its own SourcePath even if called directly
                string selfGuardDir = Path.Combine(testRoot, "self_guard");
                string selfNefDir = Path.Combine(selfGuardDir, "NEF");
                Directory.CreateDirectory(selfNefDir);
                string selfFile = Path.Combine(selfNefDir, "SELF_TEST.NEF");
                File.WriteAllBytes(selfFile, MakeMinimalTiffWithExifAndMakerNote("2026:11:23 11:00:00", null, 0, false, 0, null, null));
                ScanResult selfSr = MediaScanner.Scan(selfNefDir, new IngestRules(), CancellationToken.None);
                CopyExecutionResult selfRes = copier.Execute(selfSr.Items, selfGuardDir, "cut", new IngestRules { KeepProtectedOnCut = false }, CancellationToken.None, null, null);
                Assert(!selfRes.Succeeded && selfRes.ErrorCount == 1 && File.Exists(selfFile),
                    "SafeCopier self-overwrite guard must refuse same-path cut and preserve the original file");

                // Real local volume filesystem probe sanity check
                string localFs = DriveService.GetVolumeFileSystemName(testRoot);
                Assert(!string.IsNullOrEmpty(localFs), "Expected non-empty volume filesystem name for testRoot");

                Console.WriteLine("[33] Testing Rich Transfer History Store (aborted/errored isolation, legacy JSON compatibility, delete & clear)...");
                string richHistFile = Path.Combine(testRoot, "rich_history.json");
                List<MediaItem> histItems = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, FileName = "DSC_3301.NEF", SizeBytes = 40960000, ModifiedUnixSeconds = 1795600001 },
                    new MediaItem { Category = MediaCategories.JPG, FileName = "DSC_3301.JPG", SizeBytes = 12345678, ModifiedUnixSeconds = 1795600001 }
                };

                // 1) Aborted and primary-error batches are stored for transfer history audit, but MUST NOT trigger card-match dedup
                IngestHistoryStore.RecordBatchArchiveToFile(richHistFile, histItems, @"D:\Out\AbortRun", "", "cut", new TransferHistoryMetadata
                {
                    SourceDir = @"F:\DCIM",
                    SuccessCount = 1,
                    ErrorCount = 0,
                    WasAborted = true,
                    BytesProcessed = 40960000,
                    ElapsedSeconds = 2.5
                });
                IngestHistoryStore.RecordBatchArchiveToFile(richHistFile, histItems, @"D:\Out\ErrRun", @"E:\Sec\ErrRun", "copy", new TransferHistoryMetadata
                {
                    SourceDir = @"F:\DCIM",
                    SuccessCount = 1,
                    ErrorCount = 1,
                    WasAborted = false,
                    BytesProcessed = 40960000,
                    ElapsedSeconds = 3.1
                });
                List<CardArchiveRecord> afterFailed = IngestHistoryStore.LoadAllRecordsFromFile(richHistFile);
                Assert(afterFailed.Count == 2 && afterFailed.Any(r => r.ResultStatusCode == "aborted") && afterFailed.Any(r => r.ResultStatusCode == "error"),
                    "Aborted and errored batches must be persisted in transfer history");
                CardHistoryMatch noPolluteMatch = IngestHistoryStore.MatchCardFromFile(richHistFile, histItems);
                Assert(noPolluteMatch.MatchKind == CardMatchKind.None,
                    "Aborted/errored history entries must NEVER trigger archived-card match");

                // 2) Fully succeeded batch persists rich metadata AND activates exact card-match dedup
                string okRunDir = Path.Combine(testRoot, "hist_ok_run");
                Directory.CreateDirectory(Path.Combine(okRunDir, "NEF"));
                File.WriteAllBytes(Path.Combine(okRunDir, "NEF", "DSC_9001.NEF"), new byte[] { 1, 2, 3, 4 });
                string okRunReport = Path.Combine(okRunDir, "manifest.txt");
                IngestHistoryStore.RecordBatchArchiveToFile(richHistFile, histItems, okRunDir, @"E:\Sec\OkRun", "cut", new TransferHistoryMetadata
                {
                    SourceDir = @"F:\DCIM",
                    SuccessCount = 2,
                    SkippedCount = 0,
                    ProtectedKeptCount = 1,
                    VideoRawCount = 3,
                    ErrorCount = 0,
                    SecondaryErrorCount = 0,
                    BytesProcessed = 53305678,
                    ElapsedSeconds = 4.2,
                    ReportPath = okRunReport
                });
                List<CardArchiveRecord> all3 = IngestHistoryStore.LoadAllRecordsFromFile(richHistFile);
                Assert(all3.Count == 3 && all3[0].ResultStatusCode == "success" && all3[0].ProtectedKeptCount == 1
                    && all3[0].VideoRawCount == 3
                    && all3[0].SourceDir == @"F:\DCIM" && all3[0].ReportPath == okRunReport,
                    "Newest transfer record must preserve full rich metadata");

                // 2b) TranscoderBridge.FindProjectVideoRawSources discovers NEV/ & R3D/ subfolders cleanly and skips photo-only folders
                string rawProj = Path.Combine(testRoot, "hist_raw_proj");
                Directory.CreateDirectory(Path.Combine(rawProj, "NEV"));
                Directory.CreateDirectory(Path.Combine(rawProj, "R3D", "A001.RDC"));
                File.WriteAllBytes(Path.Combine(rawProj, "NEV", "A.NEV"), new byte[] { 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(rawProj, "R3D", "A001.RDC", "B.R3D"), new byte[] { 4, 5, 6 });
                int foundRawCnt;
                List<string> foundRawDirs = TranscoderBridge.FindProjectVideoRawSources(rawProj, out foundRawCnt);
                Assert(foundRawCnt == 2 && foundRawDirs.Count == 2,
                    "Expected FindProjectVideoRawSources to locate both NEV\\ and R3D\\ folders with 2 RAW files");
                string photoOnlyProj = Path.Combine(testRoot, "hist_photo_only");
                Directory.CreateDirectory(Path.Combine(photoOnlyProj, "NEF"));
                File.WriteAllBytes(Path.Combine(photoOnlyProj, "NEF", "P.NEF"), new byte[] { 1, 2, 3 });
                int photoRawCnt;
                List<string> photoRawDirs = TranscoderBridge.FindProjectVideoRawSources(photoOnlyProj, out photoRawCnt);
                Assert(photoRawCnt == 0 && photoRawDirs.Count == 0,
                    "Expected photo-only project directory to return 0 video RAW sources");
                CardHistoryMatch okMatch = IngestHistoryStore.MatchCardFromFile(richHistFile, histItems);
                Assert(okMatch.MatchKind == CardMatchKind.Exact && okMatch.Record != null
                    && okMatch.Record.TargetProjectDir == okRunDir
                    && okMatch.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent,
                    "Succeeded batch must match exact card fingerprint when target dir exists with media");

                // 3) Single-record delete & clear
                Assert(IngestHistoryStore.DeleteRecordFromFile(richHistFile, all3[0].RecordId, all3[0].ArchivedAtUtcTicks, all3[0].CardFingerprint),
                    "Expected DeleteRecordFromFile to remove targeted record");
                Assert(IngestHistoryStore.LoadAllRecordsFromFile(richHistFile).Count == 2, "Expected 2 records after single delete");
                Assert(IngestHistoryStore.MatchCardFromFile(richHistFile, histItems).MatchKind == CardMatchKind.None,
                    "Deleting succeeded record must clear its card-match eligibility");
                Assert(IngestHistoryStore.ClearAllRecordsInFile(richHistFile) == 2 && IngestHistoryStore.LoadAllRecordsFromFile(richHistFile).Count == 0,
                    "Expected ClearAllRecordsInFile to remove remaining 2 records");

                // 4) Legacy JSON record missing EligibleForCardMatch/RecordId must deserialize with EligibleForCardMatch=true and match cleanly
                string legacyFp; List<ulong> legacyHashes; int legacyCnt; long legacyBytes;
                IngestHistoryStore.ComputeCardSignature(histItems, out legacyFp, out legacyHashes, out legacyCnt, out legacyBytes);
                string legacyOutDir = Path.Combine(testRoot, "hist_legacy_out");
                Directory.CreateDirectory(legacyOutDir);
                File.WriteAllBytes(Path.Combine(legacyOutDir, "DSC_9001.NEF"), new byte[] { 9, 8, 7 });
                string legacyHistFile = Path.Combine(testRoot, "legacy_history.json");
                File.WriteAllText(legacyHistFile,
                    "{\"Records\":[{\"ArchivedAtUtcTicks\":639000000000000000,\"CardFingerprint\":\"" + legacyFp
                    + "\",\"FileCount\":2,\"HashVersion\":2,\"Mode\":\"copy\",\"TargetProjectDir\":\""
                    + legacyOutDir.Replace("\\", "\\\\") + "\",\"TotalBytes\":53305678}]}");
                List<CardArchiveRecord> legacyLoaded = IngestHistoryStore.LoadAllRecordsFromFile(legacyHistFile);
                Assert(legacyLoaded.Count == 1 && legacyLoaded[0].EligibleForCardMatch,
                    "Legacy JSON record missing EligibleForCardMatch must default to true");
                Assert(IngestHistoryStore.MatchCardFromFile(legacyHistFile, histItems).MatchKind == CardMatchKind.Exact,
                    "Legacy JSON record must still match card fingerprint cleanly");
                Assert(IngestHistoryStore.DeleteRecordFromFile(legacyHistFile, legacyLoaded[0].RecordId, legacyLoaded[0].ArchivedAtUtcTicks, legacyLoaded[0].CardFingerprint)
                    && IngestHistoryStore.LoadAllRecordsFromFile(legacyHistFile).Count == 0,
                    "Legacy JSON record without RecordId must still be deletable via ticks+fingerprint fallback");

                Console.WriteLine("[34] Testing SlidingWindowSpeedMeter Responsiveness/Accuracy, Real SafeCopier Speed/ETA Snapshots & Removable Eject Filtering...");
                const double MB = 1024.0 * 1024.0;
                SlidingWindowSpeedMeter meter = new SlidingWindowSpeedMeter(1.5, 0.12);
                meter.StartSegment(0.0);
                // 1) Steady 400 MB/s over 3 seconds -> exact reading (<1% error)
                for (int step = 1; step <= 30; step++)
                    meter.Record(step * 0.1, (long)(40.0 * MB));
                double steadyMbps = meter.GetBytesPerSecond(3.0) / MB;
                Assert(steadyMbps > 395.0 && steadyMbps < 405.0,
                    "Expected steady 400 MB/s reading within 1%, got " + steadyMbps.ToString("0.0"));

                // 2) Sudden speed drop from 400 MB/s -> 80 MB/s must converge rapidly within the 1.5s window (NOT dragged down by cumulative inertia)
                for (int step = 31; step <= 47; step++)
                    meter.Record(step * 0.1, (long)(8.0 * MB));
                double droppedMbps = meter.GetBytesPerSecond(4.7) / MB;
                Assert(droppedMbps > 76.0 && droppedMbps < 84.0,
                    "Expected drop from 400 -> 80 MB/s to settle within 1.7s, got " + droppedMbps.ToString("0.0"));

                // 3) Sudden ramp from 80 MB/s -> 600 MB/s must converge rapidly within the 1.5s window
                for (int step = 48; step <= 64; step++)
                    meter.Record(step * 0.1, (long)(60.0 * MB));
                double rampedMbps = meter.GetBytesPerSecond(6.4) / MB;
                Assert(rampedMbps > 590.0 && rampedMbps < 610.0,
                    "Expected ramp from 80 -> 600 MB/s to settle within 1.7s, got " + rampedMbps.ToString("0.0"));

                // 4) Complete I/O stall decays cleanly to 0 once all samples leave the 1.5s window
                double stalledMbps = meter.GetBytesPerSecond(8.2) / MB;
                Assert(stalledMbps == 0.0, "Expected stalled speed meter to decay to 0.0 MB/s, got " + stalledMbps.ToString("0.0"));

                // 5) Real SafeCopier.Execute emits accurate non-halved speed & valid ETA on real multi-MB file
                string speedSrc = Path.Combine(testRoot, "speed_src");
                string speedOut = Path.Combine(testRoot, "speed_out");
                Directory.CreateDirectory(speedSrc);
                byte[] speedPayload = new byte[12 * 1024 * 1024];
                for (int idx = 0; idx < speedPayload.Length; idx += 4096) speedPayload[idx] = (byte)(idx & 0xFF);
                File.WriteAllBytes(Path.Combine(speedSrc, "CLIP_SPEED.MOV"), speedPayload);
                MediaItem speedItem = new MediaItem
                {
                    SourcePath = Path.Combine(speedSrc, "CLIP_SPEED.MOV"),
                    FileName = "CLIP_SPEED.MOV",
                    Category = MediaCategories.H265,
                    Subcategory = "Standard",
                    SizeBytes = speedPayload.Length,
                    IsSelected = true
                };
                List<CopyProgressSnapshot> speedSnaps = new List<CopyProgressSnapshot>();
                CopyExecutionResult speedRes = copier.Execute(
                    new List<MediaItem> { speedItem }, speedOut, "copy", new IngestRules(), CancellationToken.None,
                    delegate(CopyProgressSnapshot s) { speedSnaps.Add(s); }, null);
                Assert(speedRes.Succeeded && speedSnaps.Count > 0, "Expected real SafeCopier speed test to succeed with progress snapshots");
                bool sawPositiveCopyRate = speedSnaps.Any(s => s.CopySpeedBytesPerSec > 0 && s.SpeedBytesPerSec > 0);
                bool sawValidEta = speedSnaps.Any(s => s.EtaSeconds >= 0.0 && !double.IsNaN(s.EtaSeconds) && !double.IsInfinity(s.EtaSeconds));
                Assert(sawPositiveCopyRate && sawValidEta, "Expected positive real CopySpeedBytesPerSec/SpeedBytesPerSec and valid EtaSeconds");

                // 6) Unimported hold-to-eject drive filter: ONLY IsRemovable==true, Nikon media prioritized first
                List<DriveSourceInfo> mockDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"C:\", VolumeName = "OS", IsRemovable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = @"D:\", VolumeName = "Data", IsRemovable = false, HasNikonMedia = true },
                    new DriveSourceInfo { Path = @"G:\", VolumeName = "USB_STICK", IsRemovable = true, HasNikonMedia = false },
                    new DriveSourceInfo { Path = @"E:\", VolumeName = "NIKON Z8", IsRemovable = true, HasNikonMedia = true },
                    new DriveSourceInfo { Path = @"F:\", VolumeName = "SD_CARD", IsRemovable = true, HasNikonMedia = false }
                };
                List<DriveSourceInfo> ejectable = DriveService.GetRemovableDrivesForEject(mockDrives);
                Assert(ejectable.Count == 3
                    && ejectable[0].Path == @"E:\"
                    && ejectable[1].Path == @"F:\"
                    && ejectable[2].Path == @"G:\",
                    "GetRemovableDrivesForEject must strictly exclude fixed drives (even with DCIM) and sort Nikon removable cards first");

                Console.WriteLine("[35] Testing Hardware SHA256Cng Equivalence, 8MB CopyBufferPool Reuse & HistoryPathProbeSession Root Caching...");
                // 1) SHA256Cng active provider + bit-for-bit NIST hash equivalence vs SHA256Managed across empty, small, and multi-chunk payloads
                using (System.Security.Cryptography.SHA256 fastSha = SafeCopier.CreateFastSha256())
                {
                    Assert(fastSha is System.Security.Cryptography.SHA256Cng,
                        "Expected SafeCopier.CreateFastSha256() to select hardware-accelerated SHA256Cng, got " + fastSha.GetType().Name);
                }
                string hashTestDir = Path.Combine(testRoot, "sha_cng_pool_test");
                string hashOutDir = Path.Combine(testRoot, "sha_cng_pool_out");
                Directory.CreateDirectory(hashTestDir);
                int[] testSizes = new int[] { 0, 12345, 512 * 1024, 9 * 1024 * 1024 + 777 };
                List<MediaItem> poolBatchItems = new List<MediaItem>();
                for (int si = 0; si < testSizes.Length; si++)
                {
                    string fpath = Path.Combine(hashTestDir, string.Format("DSC_POOL_{0}.NEF", si));
                    byte[] payload = new byte[testSizes[si]];
                    for (int k = 0; k < payload.Length; k += 1009) payload[k] = (byte)((k + si * 37) & 0xFF);
                    File.WriteAllBytes(fpath, payload);

                    string expectedManaged;
                    using (System.Security.Cryptography.SHA256Managed refSha = new System.Security.Cryptography.SHA256Managed())
                    {
                        byte[] refBytes = refSha.ComputeHash(payload);
                        StringBuilder sbRef = new StringBuilder(64);
                        for (int b = 0; b < refBytes.Length; b++) sbRef.Append(refBytes[b].ToString("x2"));
                        expectedManaged = sbRef.ToString();
                    }
                    string actualCng = SafeCopier.ComputeSha256(fpath, CancellationToken.None);
                    Assert(string.Equals(expectedManaged, actualCng, StringComparison.OrdinalIgnoreCase),
                        "SHA256Cng digest must match SHA256Managed bit-for-bit for size " + testSizes[si]);

                    poolBatchItems.Add(new MediaItem
                    {
                        SourcePath = fpath,
                        FileName = Path.GetFileName(fpath),
                        Category = MediaCategories.NEF,
                        Subcategory = "Standard",
                        SizeBytes = payload.Length,
                        IsSelected = true
                    });
                }

                // 2) Multi-file SafeCopier batch reuses pooled 8MB managed buffers & 4MB native aligned verify buffers cleanly
                CopyExecutionResult poolRes = copier.Execute(poolBatchItems, hashOutDir, "copy", new IngestRules(), CancellationToken.None, null, null);
                Assert(poolRes.Succeeded && poolRes.SuccessCount == 4, "Expected pooled multi-file copy batch to succeed");
                Assert(poolRes.HashProviderName == "SHA256Cng", "Expected batch HashProviderName to report SHA256Cng, got " + poolRes.HashProviderName);
                Assert(poolRes.BufferPoolAllocations >= 1 && poolRes.BufferPoolAllocations <= 3
                    && (poolRes.BufferPoolReuses + poolRes.NativeBufferPoolReuses) >= 4,
                    string.Format("Expected pooled buffer reuse across copy+verify (managed alloc={0} reuse={1}, native alloc={2} reuse={3})",
                        poolRes.BufferPoolAllocations, poolRes.BufferPoolReuses,
                        poolRes.NativeBufferPoolAllocations, poolRes.NativeBufferPoolReuses));

                // 3) HistoryPathProbeSession root extraction, root caching, online/offline detection, and cancellation safety
                Assert(HistoryPathProbeSession.ExtractVolumeOrShareRoot(@"D:\Footage\2026-11-26") == @"D:\", "Local drive root extraction failed");
                Assert(HistoryPathProbeSession.ExtractVolumeOrShareRoot(@"\\192.168.1.10\Footage\ShootA") == @"\\192.168.1.10\Footage",
                    "UNC share root extraction failed");

                string probeProj = Path.Combine(testRoot, "probe_hist_proj");
                string probeSec = Path.Combine(testRoot, "probe_hist_sec");
                Directory.CreateDirectory(Path.Combine(probeProj, "NEV"));
                Directory.CreateDirectory(probeSec);
                File.WriteAllBytes(Path.Combine(probeProj, "NEV", "P001.NEV"), new byte[] { 0, 0, 0, 8 });
                string probeRep = Path.Combine(probeProj, "manifest.txt");
                File.WriteAllText(probeRep, "ok");

                HistoryPathProbeSession probeSess = new HistoryPathProbeSession();
                CardArchiveRecord onlineRec = new CardArchiveRecord
                {
                    TargetProjectDir = probeProj,
                    TargetSecondaryDir = probeSec,
                    ReportPath = probeRep,
                    VideoRawCount = 1
                };
                HistoryRecordProbeResult onlineRes = probeSess.ProbeRecord(onlineRec, true, CancellationToken.None);
                Assert(onlineRes.TargetDirExists && onlineRes.SecondaryDirExists && onlineRes.ReportFileExists
                    && onlineRes.OnDiskVideoRawCount == 1 && onlineRes.TranscodeInputPaths.Count == 1,
                    "Expected HistoryPathProbeSession to detect online project, secondary, report, and NEV source");

                CardArchiveRecord offlineRec1 = new CardArchiveRecord
                {
                    TargetProjectDir = @"Q:\Missing_Drive_Test\Shoot1",
                    TargetSecondaryDir = @"Q:\Missing_Drive_Test\Sec1",
                    ReportPath = @"Q:\Missing_Drive_Test\Shoot1\manifest.txt",
                    VideoRawCount = 2
                };
                CardArchiveRecord offlineRec2 = new CardArchiveRecord
                {
                    TargetProjectDir = @"Q:\Missing_Drive_Test\Shoot2",
                    ReportPath = @"Q:\Missing_Drive_Test\Shoot2\manifest.txt"
                };
                HistoryRecordProbeResult offRes1 = probeSess.ProbeRecord(offlineRec1, true, CancellationToken.None);
                int rootsAfterFirstOffline = probeSess.CachedRootCount;
                HistoryRecordProbeResult offRes2 = probeSess.ProbeRecord(offlineRec2, true, CancellationToken.None);
                Assert(!offRes1.TargetDirExists && !offRes1.SecondaryDirExists && !offRes1.ReportFileExists && offRes1.OnDiskVideoRawCount == 0,
                    "Offline unmounted drive record must resolve cleanly as non-existent");
                Assert(!offRes2.TargetDirExists && probeSess.CachedRootCount == rootsAfterFirstOffline,
                    "Second record on same offline root must reuse cached root state without redundant root probes");

                CancellationTokenSource preCancelled = new CancellationTokenSource();
                preCancelled.Cancel();
                HistoryRecordProbeResult cancelledProbe = probeSess.ProbeRecord(onlineRec, true, preCancelled.Token);
                Assert(!cancelledProbe.TargetDirExists && cancelledProbe.OnDiskVideoRawCount == 0,
                    "Cancelled probe must exit immediately without hitting disk");

                Console.WriteLine("[36] Testing Multi-Camera Detection, Split-By-Shoot-Date Routing, R3D Header Metadata (Native RED1 + Nikon NCTG) & RGB Histogram...");
                // 1) Multi-camera detection & paired propagation + single-camera zero-clutter check
                string multiCamDir = Path.Combine(testRoot, "multicam_card");
                Directory.CreateDirectory(multiCamDir);
                File.WriteAllBytes(Path.Combine(multiCamDir, "Z8_0001.NEF"), BuildTestTiffWithMakeModel("NIKON CORPORATION", "NIKON Z 8"));
                File.WriteAllBytes(Path.Combine(multiCamDir, "Z8_0001.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }); // no EXIF -> inherits NIKON Z 8 from paired NEF
                File.WriteAllBytes(Path.Combine(multiCamDir, "Z9_0001.NEF"), BuildTestTiffWithMakeModel("NIKON CORPORATION", "NIKON Z 9"));
                File.WriteAllBytes(Path.Combine(multiCamDir, "ZF_0001.JPG"), BuildTestJpegWithMakeModel("NIKON CORPORATION", "NIKON Z f"));
                ScanResult multiCamSr = MediaScanner.Scan(multiCamDir, new IngestRules(), CancellationToken.None);
                int multiCamUnknown;
                List<CameraModelSummary> camSummaries = MediaScanner.CollectCameraModelSummaries(multiCamSr.Items, false, out multiCamUnknown);
                Assert(camSummaries.Count == 3 && multiCamUnknown == 0
                    && camSummaries[0].Model == "NIKON Z 8" && camSummaries[0].Count == 2,
                    "Expected 3 distinct camera models with paired JPG inheriting NIKON Z 8 (count=2), got " + camSummaries.Count);

                // Single-camera list must yield Count == 1 (UI keeps filter collapsed)
                List<MediaItem> singleCamOnly = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, CameraModel = "NIKON Z 8" },
                    new MediaItem { Category = MediaCategories.JPG, CameraModel = "NIKON Z 8" }
                };
                int singleCamUnk;
                Assert(MediaScanner.CollectCameraModelSummaries(singleCamOnly, false, out singleCamUnk).Count == 1,
                    "Single-camera shoot must return only 1 camera model summary");

                // 2) Split-By-Shoot-Date routing + paired WAV + TranscoderBridge date-subfolder discovery + JSON settings roundtrip
                IngestSettings splitDef = IngestSettings.CreateDefault();
                Assert(!splitDef.SplitByShootDate && !splitDef.ToRules().SplitByShootDate,
                    "Default SplitByShootDate must be false");
                string splitSetFile = Path.Combine(testRoot, "split_settings.json");
                splitDef.SplitByShootDate = true;
                splitDef.DateFormatStyle = "dot_pad";
                PuddingIngest.Core.SettingsStore.SaveToFile(splitDef, splitSetFile);
                IngestSettings splitLoaded = PuddingIngest.Core.SettingsStore.LoadFromFile(splitSetFile);
                Assert(splitLoaded.SplitByShootDate && splitLoaded.ToRules().SplitByShootDate && splitLoaded.ToRules().DateFormatStyle == "dot_pad",
                    "SplitByShootDate and DateFormatStyle must persist cleanly");

                string splitSrc = Path.Combine(testRoot, "split_date_src");
                string splitOut = Path.Combine(testRoot, "split_date_out");
                Directory.CreateDirectory(splitSrc);
                File.WriteAllBytes(Path.Combine(splitSrc, "DAY1_001.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:20 09:30:00", null, 0, false, 0, null, null));
                File.WriteAllBytes(Path.Combine(splitSrc, "DAY1_001.WAV"), Encoding.ASCII.GetBytes("RIFFday1wav"));
                File.WriteAllBytes(Path.Combine(splitSrc, "DAY2_001.NEF"), MakeMinimalTiffWithExifAndMakerNote("2026:11:21 15:45:00", null, 0, false, 0, null, null));
                IngestRules splitRules = new IngestRules { SplitByShootDate = true, DateFormatStyle = "dash_pad" };
                ScanResult splitSr = MediaScanner.Scan(splitSrc, splitRules, CancellationToken.None);
                List<DateTime> splitDates = MediaScanner.CollectDistinctShootDates(splitSr.Items, true, false);
                Assert(splitDates.Count == 2 && splitDates[0] == new DateTime(2026, 11, 20) && splitDates[1] == new DateTime(2026, 11, 21),
                    "Expected CollectDistinctShootDates to detect 2 distinct shoot dates");
                CopyExecutionResult splitCopyRes = copier.Execute(splitSr.Items, splitOut, "copy", splitRules, CancellationToken.None, null, null);
                Assert(splitCopyRes.Succeeded
                    && File.Exists(Path.Combine(splitOut, Path.Combine("2026-11-20", Path.Combine("NEF", "DAY1_001.NEF"))))
                    && File.Exists(Path.Combine(splitOut, Path.Combine("2026-11-20", Path.Combine("NEF", "DAY1_001.WAV"))))
                    && File.Exists(Path.Combine(splitOut, Path.Combine("2026-11-21", Path.Combine("NEF", "DAY2_001.NEF")))),
                    "SplitByShootDate copy must place each day's NEFs and paired WAVs under <YYYY-MM-DD>\\NEF\\");

                // TranscoderBridge must discover video RAWs inside date-split subfolders too
                string splitRawProj = Path.Combine(testRoot, "split_raw_proj");
                Directory.CreateDirectory(Path.Combine(splitRawProj, Path.Combine("2026-11-20", "NEV")));
                Directory.CreateDirectory(Path.Combine(splitRawProj, Path.Combine("2026-11-21", "R3D")));
                File.WriteAllBytes(Path.Combine(splitRawProj, Path.Combine("2026-11-20", Path.Combine("NEV", "C01.NEV"))), new byte[] { 1, 2, 3, 4 });
                File.WriteAllBytes(Path.Combine(splitRawProj, Path.Combine("2026-11-21", Path.Combine("R3D", "C02.R3D"))), new byte[] { 5, 6, 7, 8 });
                int splitRawCnt;
                List<string> splitRawDirs = TranscoderBridge.FindProjectVideoRawSources(splitRawProj, out splitRawCnt);
                Assert(splitRawCnt == 2 && splitRawDirs.Count == 2,
                    "TranscoderBridge.FindProjectVideoRawSources must locate NEV/R3D inside date-split subfolders");

                // 3) Native RED1 R3D binary header parsing (width, height, fps, RDVO duration, camera model)
                string nativeR3dPath = Path.Combine(testRoot, "A001_C001_0101AB_001.R3D");
                byte[] redHdr = new byte[256];
                WriteBeU32(redHdr, 0, 256u);
                Encoding.ASCII.GetBytes("RED1").CopyTo(redHdr, 4);
                redHdr[8] = 1; redHdr[9] = 2;
                WriteBeU32(redHdr, 0x34, 8192u); // width
                WriteBeU32(redHdr, 0x38, 4320u); // height
                WriteBeU16(redHdr, 0x3E, 24000); // fps num
                WriteBeU16(redHdr, 0x40, 1001);  // fps den (23.976 fps)
                Encoding.ASCII.GetBytes("RED V-RAPTOR 8K VV").CopyTo(redHdr, 0x60);
                // Append RDVO atom with 240 frame offsets -> ~10.01s duration
                byte[] rdvoAtom = new byte[8 + 240 * 4];
                WriteBeU32(rdvoAtom, 0, (uint)rdvoAtom.Length);
                Encoding.ASCII.GetBytes("RDVO").CopyTo(rdvoAtom, 4);
                byte[] fullNativeR3d = new byte[redHdr.Length + rdvoAtom.Length];
                Buffer.BlockCopy(redHdr, 0, fullNativeR3d, 0, redHdr.Length);
                Buffer.BlockCopy(rdvoAtom, 0, fullNativeR3d, redHdr.Length, rdvoAtom.Length);
                File.WriteAllBytes(nativeR3dPath, fullNativeR3d);

                MovInspectionResult redMeta = MediaMetadataParser.InspectR3dMetadata(nativeR3dPath, DateTime.Now);
                Assert(redMeta.Width == 8192 && redMeta.Height == 4320
                    && redMeta.Fps > 23.95 && redMeta.Fps < 24.0
                    && redMeta.DurationSeconds > 9.9 && redMeta.DurationSeconds < 10.2
                    && redMeta.CameraModel == "RED V-RAPTOR 8K VV",
                    string.Format("Native RED1 R3D parse mismatch: {0}x{1} {2:0.##}fps {3:0.0}s model={4}",
                        redMeta.Width, redMeta.Height, redMeta.Fps, redMeta.DurationSeconds, redMeta.CameraModel));

                // Also verify real Nikon ZR QuickTime-wrapped .R3D if optional sample path is provided via environment variable
                string realZrR3d = Environment.GetEnvironmentVariable("PUDDING_TEST_R3D_SAMPLE");
                if (!string.IsNullOrWhiteSpace(realZrR3d) && File.Exists(realZrR3d))
                {
                    MovInspectionResult zrMeta = MediaMetadataParser.InspectR3dMetadata(realZrR3d, File.GetLastWriteTime(realZrR3d));
                    Assert(zrMeta.IsQuickTimeWrapped && zrMeta.CameraModel == "NIKON ZR"
                        && zrMeta.Width > 4000 && zrMeta.Height > 2000
                        && zrMeta.Fps > 59.0 && zrMeta.Fps < 60.1
                        && zrMeta.DurationSeconds > 10.0,
                        string.Format("Real Nikon ZR R3D parse mismatch: {0}x{1} {2:0.##}fps {3:0.0}s model={4}",
                            zrMeta.Width, zrMeta.Height, zrMeta.Fps, zrMeta.DurationSeconds, zrMeta.CameraModel));
                }

                // 4) RGB Histogram computation accuracy on synthetic 4-quadrant BGRA32 bitmap
                byte[] histPx = new byte[100 * 100 * 4];
                for (int hy = 0; hy < 100; hy++)
                {
                    for (int hx = 0; hx < 100; hx++)
                    {
                        int ho = (hy * 100 + hx) * 4;
                        if (hy < 50 && hx < 50) { histPx[ho] = 0; histPx[ho + 1] = 0; histPx[ho + 2] = 0; }         // pure black (25%)
                        else if (hy < 50)       { histPx[ho] = 255; histPx[ho + 1] = 255; histPx[ho + 2] = 255; }   // pure white (25%)
                        else if (hx < 50)       { histPx[ho] = 20; histPx[ho + 1] = 120; histPx[ho + 2] = 200; }    // midtone orange-red (25%)
                        else                    { histPx[ho] = 180; histPx[ho + 1] = 100; histPx[ho + 2] = 50; }    // midtone blue (25%)
                        histPx[ho + 3] = 255;
                    }
                }
                System.Windows.Media.Imaging.BitmapSource histBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    100, 100, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, histPx, 400);
                histBmp.Freeze();
                ImageHistogramData hData = IngestThumbnailService.ComputeRgbHistogram(histBmp);
                Assert(hData != null && hData.SampledPixels == 10000
                    && Math.Abs(hData.ShadowClipPercent - 25.0) < 0.2
                    && Math.Abs(hData.HighlightClipPercent - 25.0) < 0.2
                    && hData.Red[200] == 2500 && hData.Blue[180] == 2500 && hData.Green[120] == 2500,
                    string.Format("Histogram computation mismatch: sampled={0} shadow={1:0.0}% high={2:0.0}%",
                        hData != null ? hData.SampledPixels : -1,
                        hData != null ? hData.ShadowClipPercent : -1,
                        hData != null ? hData.HighlightClipPercent : -1));

                Console.WriteLine("[37] Testing Thunderbolt/USB4 External Reader Hardware Classification, System-Drive Eject Guard, Completion Sound Setting & Recent Target Dirs...");
                // 1) Hardware classification matrix: OS drive & internal fixed drives MUST NEVER be ejectable
                DriveHardwareClassification sysCls = DriveService.ClassifyDriveHardware(
                    DriveType.Fixed, true, DriveService.BusTypeUsb, true, true, true, true);
                Assert(!sysCls.IsEjectable && !sysCls.IsExternalReader && sysCls.DriveTypeText == "本地磁盘",
                    "OS system drive must NEVER be marked ejectable even if bus/hotplug flags are set");

                DriveHardwareClassification internalNvme = DriveService.ClassifyDriveHardware(
                    DriveType.Fixed, false, DriveService.BusTypeNvme, false, false, false, true);
                Assert(!internalNvme.IsEjectable && !internalNvme.IsExternalReader && internalNvme.DriveTypeText == "本地磁盘",
                    "Internal fixed NVMe disk (even with DCIM folder) must strictly NOT be marked ejectable");

                DriveHardwareClassification tradSd = DriveService.ClassifyDriveHardware(
                    DriveType.Removable, false, DriveService.BusTypeUsb, true, false, false, true);
                Assert(tradSd.IsEjectable && !tradSd.IsExternalReader && tradSd.DriveTypeText == "存储卡/移动盘",
                    "Traditional DriveType.Removable card must classify as ejectable 存储卡/移动盘");

                DriveHardwareClassification tbCfexpress = DriveService.ClassifyDriveHardware(
                    DriveType.Fixed, false, DriveService.BusTypeNvme, false, false, true, true);
                Assert(tbCfexpress.IsEjectable && tbCfexpress.IsExternalReader && tbCfexpress.DriveTypeText == "雷电/NVMe 读卡器",
                    "Thunderbolt/USB4 NVMe CFexpress reader (Fixed + NVMe + DevNodeRemovable) must classify as 雷电/NVMe 读卡器");

                DriveHardwareClassification usbFixedReader = DriveService.ClassifyDriveHardware(
                    DriveType.Fixed, false, DriveService.BusTypeUsb, false, false, false, false);
                Assert(usbFixedReader.IsEjectable && usbFixedReader.IsExternalReader && usbFixedReader.DriveTypeText == "外置读卡器/移动盘",
                    "External USB Fixed reader/SSD must classify as ejectable 外置读卡器/移动盘");

                // 2) GetRemovableDrivesForEject includes external Thunderbolt readers while rejecting OS drive & internal fixed drives
                List<DriveSourceInfo> mixedHwDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = DriveService.GetSystemDriveRoot(), VolumeName = "OS", IsRemovable = false, IsEjectable = true, HasNikonMedia = true },
                    new DriveSourceInfo { Path = @"D:\", VolumeName = "InternalNVMe", IsRemovable = false, IsEjectable = false, HasNikonMedia = true },
                    new DriveSourceInfo { Path = @"H:\", VolumeName = "TB_CFX", IsRemovable = false, IsEjectable = true, IsExternalReader = true, HasNikonMedia = true },
                    new DriveSourceInfo { Path = @"G:\", VolumeName = "USB_SSD", IsRemovable = false, IsEjectable = true, IsExternalReader = true, HasNikonMedia = false },
                    new DriveSourceInfo { Path = @"F:\", VolumeName = "SD_CARD", IsRemovable = true, IsEjectable = true, IsExternalReader = false, HasNikonMedia = false }
                };
                List<DriveSourceInfo> filteredEject = DriveService.GetRemovableDrivesForEject(mixedHwDrives);
                Assert(filteredEject.Count == 3
                    && filteredEject[0].Path == @"H:\"
                    && filteredEject[1].Path == @"F:\"
                    && filteredEject[2].Path == @"G:\",
                    "GetRemovableDrivesForEject must include Thunderbolt/USB external readers, reject OS & internal disks, and prioritize Nikon media first");

                // 3) System drive eject refusal + live GetAvailableDrives sanity check
                string sysEjectMsg;
                bool sysEjectOk = DriveService.EjectRemovableDrive(DriveService.GetSystemDriveRoot(), out sysEjectMsg);
                Assert(!sysEjectOk && !string.IsNullOrEmpty(sysEjectMsg),
                    "EjectRemovableDrive must strictly refuse OS system drive");
                List<DriveSourceInfo> liveDrives = DriveService.GetAvailableDrives();
                DriveSourceInfo liveSys = liveDrives.FirstOrDefault(d => DriveService.IsSystemDrive(d.Path));
                Assert(liveSys != null && !liveSys.IsEjectable && !liveSys.CanSafeEject,
                    "Live GetAvailableDrives() must mark the current OS system drive as non-ejectable");

                // 4) PlayCompletionSound default & legacy JSON upgrade + RecentTargetRootDirs / RecentSecondaryRootDirs management
                IngestSettings soundDef = IngestSettings.CreateDefault();
                Assert(soundDef.PlayCompletionSound, "Default PlayCompletionSound must be true");
                string legacySoundJson = Path.Combine(testRoot, "legacy_sound_recent.json");
                File.WriteAllText(legacySoundJson, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings loadedSound = PuddingIngest.Core.SettingsStore.LoadFromFile(legacySoundJson);
                Assert(loadedSound.PlayCompletionSound && loadedSound.RecentTargetRootDirs != null && loadedSound.RecentSecondaryRootDirs != null,
                    "Legacy settings missing PlayCompletionSound/RecentDirs must default to PlayCompletionSound=true and empty lists");

                List<string> rec = new List<string>();
                rec = IngestSettings.RecordRecentDirectory(rec, @"D:\Footage\Project1\", IngestSettings.MaxRecentTargetDirs);
                rec = IngestSettings.RecordRecentDirectory(rec, @"E:\", IngestSettings.MaxRecentTargetDirs);
                rec = IngestSettings.RecordRecentDirectory(rec, @"F:\Archive\Shoot2", IngestSettings.MaxRecentTargetDirs);
                rec = IngestSettings.RecordRecentDirectory(rec, @"G:\Archive\Shoot3", IngestSettings.MaxRecentTargetDirs);
                rec = IngestSettings.RecordRecentDirectory(rec, @"H:\Archive\Shoot4", IngestSettings.MaxRecentTargetDirs);
                rec = IngestSettings.RecordRecentDirectory(rec, @"I:\Archive\Shoot5", IngestSettings.MaxRecentTargetDirs);
                // Cap at 5 -> oldest Project1 dropped
                Assert(rec.Count == 5 && rec[0] == @"I:\Archive\Shoot5" && rec[4] == @"E:\",
                    "Recent directories must cap at 5 items and preserve root drive trailing backslash (E:\\)");
                // Case-insensitive dedup + promote to top
                rec = IngestSettings.RecordRecentDirectory(rec, @"e:\", IngestSettings.MaxRecentTargetDirs);
                Assert(rec.Count == 5 && string.Equals(rec[0], @"e:\", StringComparison.OrdinalIgnoreCase)
                    && rec.Count(x => string.Equals(x, @"E:\", StringComparison.OrdinalIgnoreCase)) == 1,
                    "Recording existing directory with different casing must deduplicate and promote to index 0");

                loadedSound.PlayCompletionSound = false;
                loadedSound.RecentTargetRootDirs = rec;
                loadedSound.RecentSecondaryRootDirs = IngestSettings.RecordRecentDirectory(null, @"Z:\Mirror\Backup\", IngestSettings.MaxRecentTargetDirs);
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedSound, legacySoundJson);
                IngestSettings reloadedSound = PuddingIngest.Core.SettingsStore.LoadFromFile(legacySoundJson);
                Assert(!reloadedSound.PlayCompletionSound
                    && reloadedSound.RecentTargetRootDirs.Count == 5
                    && reloadedSound.RecentSecondaryRootDirs.Count == 1
                    && reloadedSound.RecentSecondaryRootDirs[0] == @"Z:\Mirror\Backup",
                    "PlayCompletionSound=false and RecentTargetRootDirs/RecentSecondaryRootDirs must roundtrip cleanly");

                Console.WriteLine("[38] Testing Portrait Video tkhd Rotation, Embedded Preview Auto-Rotation, Double-Rotation Guard, Photo Orientation & ThumbnailFitMode...");
                // 1) tkhd 3x3 matrix rotation parsing (0 / 90 CW / 180 / 270 CW)
                Assert(MediaMetadataParser.ParseTkhdRotationMatrix(0x00010000, 0, 0, 0x00010000) == 0, "Identity matrix must parse as 0 deg");
                Assert(MediaMetadataParser.ParseTkhdRotationMatrix(0, 0x00010000, unchecked((int)0xFFFF0000), 0) == 90, "90 CW matrix must parse as 90 deg");
                Assert(MediaMetadataParser.ParseTkhdRotationMatrix(unchecked((int)0xFFFF0000), 0, 0, unchecked((int)0xFFFF0000)) == 180, "180 matrix must parse as 180 deg");
                Assert(MediaMetadataParser.ParseTkhdRotationMatrix(0, unchecked((int)0xFFFF0000), 0x00010000, 0) == 270, "270 CW matrix must parse as 270 deg");
                Assert(MediaMetadataParser.RotationDegreesToExifOrientation(90) == 6
                    && MediaMetadataParser.RotationDegreesToExifOrientation(180) == 3
                    && MediaMetadataParser.RotationDegreesToExifOrientation(270) == 8
                    && MediaMetadataParser.RotationDegreesToExifOrientation(0) == 1,
                    "RotationDegreesToExifOrientation mapping mismatch");

                // 2) Synthetic vertical Nikon MOV with 1920x1080 stsd + 90 CW tkhd + unrotated landscape 320x180 NCDT/NCM1 JPEG
                string portMediaDir = Path.Combine(testRoot, "portrait_media_test");
                Directory.CreateDirectory(portMediaDir);
                byte[] landThumbJpg = MakeSyntheticSolidJpeg(320, 180, 0x22, 0x88, 0xEE);
                byte[] portPreRotJpg = MakeSyntheticSolidJpeg(180, 320, 0xEE, 0x55, 0x33);

                string portMovPath = Path.Combine(portMediaDir, "VERT_CLIP.MOV");
                File.WriteAllBytes(portMovPath, MakeSyntheticRotatedMovWithNcdt("hvc1", 1920, 1080, 90, landThumbJpg));

                MovInspectionResult portMovMeta = MediaMetadataParser.InspectMovMetadata(portMovPath, DateTime.Now);
                Assert(portMovMeta.RotationDegrees == 90
                    && portMovMeta.EncodedWidth == 1920 && portMovMeta.EncodedHeight == 1080
                    && portMovMeta.Width == 1080 && portMovMeta.Height == 1920
                    && portMovMeta.IsPortrait,
                    string.Format("Vertical MOV metadata mismatch: rot={0} disp={1}x{2} enc={3}x{4}",
                        portMovMeta.RotationDegrees, portMovMeta.Width, portMovMeta.Height, portMovMeta.EncodedWidth, portMovMeta.EncodedHeight));

                // Double-rotation guard: landscape JPEG + 90 deg -> orient 6; already-portrait JPEG + 90 deg -> orient 1
                Assert(IngestThumbnailService.ResolveQuickTimePreviewOrientation(landThumbJpg, 90) == 6,
                    "Landscape embedded JPEG inside 90-deg MOV must resolve to EXIF orientation 6");
                Assert(IngestThumbnailService.ResolveQuickTimePreviewOrientation(portPreRotJpg, 90) == 1,
                    "Already-portrait embedded JPEG inside 90-deg MOV must NOT double-rotate (must resolve to orientation 1)");

                // Fast thumbnail & High-Res preview of the vertical MOV must BOTH come out upright (PixelHeight > PixelWidth)
                MediaItem portMovItem = new MediaItem { SourcePath = portMovPath, FileName = "VERT_CLIP.MOV", Category = MediaCategories.H265, RotationDegrees = 90 };
                bool portNeedShell;
                ThumbnailResult portMovThumb = IngestThumbnailService.ExtractFastThumbnail(portMovItem, 320, out portNeedShell);
                Assert(portMovThumb.Success && portMovThumb.Bitmap != null && portMovThumb.Bitmap.PixelHeight > portMovThumb.Bitmap.PixelWidth,
                    string.Format("Vertical MOV fast thumbnail must be auto-rotated upright, got {0}x{1}",
                        portMovThumb.Bitmap != null ? portMovThumb.Bitmap.PixelWidth : 0,
                        portMovThumb.Bitmap != null ? portMovThumb.Bitmap.PixelHeight : 0));
                ThumbnailResult portMovHiRes = IngestThumbnailService.ExtractHighResPreview(portMovItem);
                Assert(portMovHiRes.Success && portMovHiRes.Bitmap != null && portMovHiRes.Bitmap.PixelHeight > portMovHiRes.Bitmap.PixelWidth,
                    "Vertical MOV high-res preview must be auto-rotated upright");

                // 3) Long-edge decode budget: 600x900 native portrait JPEG decoded with maxLongEdge=300 must be ~200x300 (height==300), NOT 300x450
                byte[] tallJpg = MakeSyntheticSolidJpeg(600, 900, 0x33, 0xAA, 0x66);
                System.Windows.Media.Imaging.BitmapSource tallDecoded = IngestThumbnailService.DecodeFrozenBitmap(tallJpg, 300, 1);
                Assert(tallDecoded != null && tallDecoded.PixelHeight == 300 && tallDecoded.PixelWidth == 200,
                    string.Format("Long-edge portrait decode expected 200x300, got {0}x{1}",
                        tallDecoded != null ? tallDecoded.PixelWidth : 0,
                        tallDecoded != null ? tallDecoded.PixelHeight : 0));

                // 4) Scanner portrait vs landscape classification across NEF (Orientation=6), native portrait JPG, landscape JPG, and rotated MOV
                string portJpgPath = Path.Combine(portMediaDir, "PORT_PHOTO.JPG");
                string landJpgPath = Path.Combine(portMediaDir, "LAND_PHOTO.JPG");
                File.WriteAllBytes(portJpgPath, tallJpg);
                File.WriteAllBytes(landJpgPath, landThumbJpg);
                ScanResult orientSr = MediaScanner.Scan(portMediaDir, new IngestRules(), CancellationToken.None);
                MediaItem scannedPortMov = orientSr.Items.First(x => x.FileName == "VERT_CLIP.MOV");
                MediaItem scannedPortJpg = orientSr.Items.First(x => x.FileName == "PORT_PHOTO.JPG");
                MediaItem scannedLandJpg = orientSr.Items.First(x => x.FileName == "LAND_PHOTO.JPG");
                Assert(scannedPortMov.IsPortrait && scannedPortMov.VideoCodec.Contains("1080×1920") && scannedPortMov.VideoCodec.Contains("竖屏"),
                    "Scanned vertical MOV must be IsPortrait=true and format codec label with 1080×1920 · 竖屏, got: " + scannedPortMov.VideoCodec);
                Assert(scannedPortJpg.IsPortrait && scannedPortJpg.MediaWidth == 600 && scannedPortJpg.MediaHeight == 900,
                    "Scanned portrait JPG must detect SOF0 dimensions 600x900 and IsPortrait=true");
                Assert(scannedLandJpg.IsLandscape && scannedLandJpg.MediaWidth == 320 && scannedLandJpg.MediaHeight == 180,
                    "Scanned landscape JPG must detect SOF0 dimensions 320x180 and IsLandscape=true");

                // 5) ThumbnailFitMode default ("contain"), legacy JSON upgrade, and "cover" roundtrip
                IngestSettings fitDef = IngestSettings.CreateDefault();
                Assert(fitDef.ThumbnailFitMode == "contain", "Default ThumbnailFitMode must be 'contain' (full uncropped)");
                string legacyFitJson = Path.Combine(testRoot, "legacy_fit_mode.json");
                File.WriteAllText(legacyFitJson, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings loadedFit = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyFitJson);
                Assert(loadedFit.ThumbnailFitMode == "contain", "Legacy settings missing ThumbnailFitMode must default to 'contain'");
                loadedFit.ThumbnailFitMode = "cover";
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedFit, legacyFitJson);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(legacyFitJson).ThumbnailFitMode == "cover",
                    "ThumbnailFitMode='cover' must persist across save/reload");

                Console.WriteLine("[39] Testing Fluid ListView Column Layout (Fullscreen Fill, Unclipped 60x40 Thumb Column & Timestamp/Size Headroom)...");
                double[] testWidths = new double[] { 620.0, 772.0, 804.0, 1440.0, 2080.0 };
                for (int wi = 0; wi < testWidths.Length; wi++)
                {
                    double aw = testWidths[wi];
                    ListColumnWidths cw = ListColumnLayoutHelper.Compute(aw);
                    Assert(cw.Thumb >= ListColumnLayoutHelper.MinThumbColumnWidth,
                        string.Format("Thumb column must stay >= {0}px (got {1}) at avail={2} so 60x40 thumbnail corners are never clipped",
                            ListColumnLayoutHelper.MinThumbColumnWidth, cw.Thumb, aw));
                    Assert(cw.Time >= 92.0 && cw.Size >= 70.0 && cw.Action == 0.0,
                        string.Format("Time/Size columns must not truncate and Action column must be merged (time={1}, size={2}, act={3}) at avail={0}",
                            aw, cw.Time, cw.Size, cw.Action));
                    if (aw >= 772.0)
                    {
                        Assert(Math.Abs(cw.TotalWidth - aw) <= 1.0,
                            string.Format("Fluid ListView must fill 100% width with zero overflow or right whitespace at avail={0}, got total={1}", aw, cw.TotalWidth));
                        Assert(cw.Exif >= 72.0 && cw.Target >= 104.0,
                            string.Format("Exif and Target (with embedded locate button) columns must stay visible and proportional at avail={0}", aw));
                    }
                }
                MediaItem t39TimeItem = new MediaItem
                {
                    FileName = "ZZ8_2281.NEF",
                    SizeBytes = 51369574,
                    ShootTime = new DateTime(2026, 11, 7, 16, 9, 15)
                };
                Assert(t39TimeItem.ShootTimeShort == "11-07 16:09",
                    "Card/list browsing ShootTimeShort must use compact minute precision MM-dd HH:mm (got: " + t39TimeItem.ShootTimeShort + ")");
                Assert(t39TimeItem.ShootTimeText == "2026-11-07 16:09:15",
                    "Detail-window ShootTimeText must preserve full second-precision yyyy-MM-dd HH:mm:ss (got: " + t39TimeItem.ShootTimeText + ")");
                Assert(t39TimeItem.ThumbnailToolTip.Contains("拍摄时间：2026-11-07 16:09:15"),
                    "Card/row ThumbnailToolTip must include full second-precision shoot timestamp (got: " + t39TimeItem.ThumbnailToolTip + ")");
                ListColumnWidths fsCols = ListColumnLayoutHelper.Compute(1440.0);
                Assert(fsCols.Exif >= 260.0 && fsCols.Target >= 340.0 && fsCols.Name >= 210.0,
                    string.Format("Fullscreen 1080p columns must expand generously (name={0}, exif={1}, target={2})",
                        fsCols.Name, fsCols.Exif, fsCols.Target));
                Assert(Math.Abs(fsCols.Select - 36.0) < 0.01 && Math.Abs(fsCols.Thumb - 76.0) < 0.01 && Math.Abs(fsCols.Action) < 0.01,
                    string.Format("Locked edge columns must stay exact with merged Action=0 (select={0}, thumb={1}, action={2})",
                        fsCols.Select, fsCols.Thumb, fsCols.Action));
                MediaItem fStarLock = new MediaItem { StarRating = 5, IsProtected = true };
                MediaItem fStarOnly = new MediaItem { StarRating = 5, IsProtected = false };
                MediaItem fLockOnly = new MediaItem { StarRating = 0, IsProtected = true };
                MediaItem fNone = new MediaItem { StarRating = 0, IsProtected = false };
                Assert(fStarLock.FlagSortScore > fStarOnly.FlagSortScore
                    && fStarOnly.FlagSortScore > fLockOnly.FlagSortScore
                    && fLockOnly.FlagSortScore > fNone.FlagSortScore,
                    "FlagSortScore must order 5★+Lock > 5★ > Lock > Unflagged");

                Console.WriteLine("[40] Testing Dynamic Proportional Tile Panel Geometry (3:2 & 16:9 Exact Ratio, Wide Column Scaling & Settings Persistence)...");
                IngestSettings aspectDef = IngestSettings.CreateDefault();
                Assert(aspectDef.ThumbnailAspectRatio == "3:2"
                    && Math.Abs(IngestSettings.GetThumbnailAspectRatioValue("3:2") - 1.5) < 0.001
                    && Math.Abs(IngestSettings.GetThumbnailAspectRatioValue("16:9") - (16.0 / 9.0)) < 0.001,
                    "Default ThumbnailAspectRatio must be '3:2' (1.5) and '16:9' must map to 16/9");

                string legacyAspectJson = Path.Combine(testRoot, "legacy_aspect.json");
                File.WriteAllText(legacyAspectJson, "{\"SettingsVersion\":3,\"DarkTheme\":false}");
                IngestSettings loadedAspect = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyAspectJson);
                Assert(loadedAspect.ThumbnailAspectRatio == "3:2", "Legacy settings missing ThumbnailAspectRatio must default to '3:2'");
                loadedAspect.ThumbnailAspectRatio = "16:9";
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedAspect, legacyAspectJson);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(legacyAspectJson).ThumbnailAspectRatio == "16:9",
                    "ThumbnailAspectRatio='16:9' must roundtrip cleanly");

                // Wide / fullscreen column scaling must no longer cap Large cards at 6 columns or stretch boxes into 2:1+ bars
                int cols1280L = VirtualizingTilePanel.ComputeColumnsForWidth(796.0, false);
                int cols1080L = VirtualizingTilePanel.ComputeColumnsForWidth(1456.0, false);
                int cols2kL = VirtualizingTilePanel.ComputeColumnsForWidth(2040.0, false);
                int cols1080S = VirtualizingTilePanel.ComputeColumnsForWidth(1456.0, true);
                Assert(cols1280L == 4 && cols1080L >= 7 && cols2kL >= 10 && cols1080S >= 11,
                    string.Format("Tile column scaling mismatch: 1280L={0}, 1080L={1}, 2kL={2}, 1080S={3}",
                        cols1280L, cols1080L, cols2kL, cols1080S));

                double tileW1080 = 1456.0 / cols1080L;
                double innerW1080 = tileW1080 - 8.6;
                double thumbH32 = VirtualizingTilePanel.ComputeThumbHeightForTileWidth(tileW1080, false, 1.5);
                double thumbH169 = VirtualizingTilePanel.ComputeThumbHeightForTileWidth(tileW1080, false, 16.0 / 9.0);
                Assert(Math.Abs((innerW1080 / thumbH32) - 1.5) < 0.02,
                    string.Format("3:2 fullscreen thumb box must preserve exact 1.50 ratio, got {0:0.000} ({1:0.#}x{2})",
                        innerW1080 / thumbH32, innerW1080, thumbH32));
                Assert(Math.Abs((innerW1080 / thumbH169) - (16.0 / 9.0)) < 0.025,
                    string.Format("16:9 fullscreen thumb box must preserve exact 1.778 ratio, got {0:0.000} ({1:0.#}x{2})",
                        innerW1080 / thumbH169, innerW1080, thumbH169));
                Assert(thumbH32 > thumbH169 + 15.0, "3:2 thumbnail box must be meaningfully taller than 16:9 for higher photo utilization");

                // Compact video spec shorthand (8K/6K/5.4K/4K/1080p + integer fps; portrait video uses long edge; photos stay empty)
                Assert(MediaItem.FormatCompactVideoSpec(8256, 4644, 59.94) == "8K 60p", "8.3K 59.94fps must format as '8K 60p'");
                Assert(MediaItem.FormatCompactVideoSpec(6048, 3402, 23.976) == "6K 24p", "6K 23.976fps must format as '6K 24p'");
                Assert(MediaItem.FormatCompactVideoSpec(3840, 2160, 119.88) == "4K 120p", "4K 119.88fps must format as '4K 120p'");
                Assert(MediaItem.FormatCompactVideoSpec(2160, 3840, 29.97) == "4K 30p", "Portrait 9:16 4K 29.97fps must format as '4K 30p'");
                Assert(MediaItem.FormatCompactVideoSpec(1920, 1080, 59.94) == "1080p 60p", "1080p 59.94fps proxy must format as '1080p 60p'");
                MediaItem photoSpecCheck = new MediaItem { Category = MediaCategories.NEF, MediaWidth = 8256, MediaHeight = 5504 };
                Assert(!photoSpecCheck.HasVideoSpecShort && photoSpecCheck.VideoSpecShort == "",
                    "Photo items must NOT display VideoSpecShort");
                MediaItem videoSpecCheck = new MediaItem { Category = MediaCategories.NEV, VideoWidth = 8256, VideoHeight = 4644, VideoFps = 59.94 };
                Assert(videoSpecCheck.HasVideoSpecShort && videoSpecCheck.VideoSpecShort == "8K 60p",
                    "Video item VideoSpecShort must report '8K 60p'");

                // Paired MP4 proxy must read its OWN 1080p dimensions rather than falsely inheriting parent 8K NEV width
                string proxySpecDir = Path.Combine(testRoot, "proxy_spec_test");
                Directory.CreateDirectory(proxySpecDir);
                File.WriteAllBytes(Path.Combine(proxySpecDir, "CLIP_8K.NEV"), BuildSyntheticQuickTimeMov("nraw", 8256, 4644, 300, 60000, 300300, false, false));
                File.WriteAllBytes(Path.Combine(proxySpecDir, "CLIP_8K.MP4"), BuildSyntheticQuickTimeMov("hvc1", 1920, 1080, 300, 60000, 300300, false, false));
                ScanResult proxySpecSr = MediaScanner.Scan(proxySpecDir, new IngestRules(), CancellationToken.None);
                MediaItem scanned8kNev = proxySpecSr.Items.First(x => x.FileName == "CLIP_8K.NEV");
                MediaItem scanned1080Proxy = proxySpecSr.Items.First(x => x.FileName == "CLIP_8K.MP4");
                Assert(scanned8kNev.VideoSpecShort == "8K 60p" && scanned1080Proxy.VideoSpecShort == "1080p 60p",
                    string.Format("Expected NEV='8K 60p' and paired proxy='1080p 60p', got NEV='{0}', MP4='{1}'",
                        scanned8kNev.VideoSpecShort, scanned1080Proxy.VideoSpecShort));

                Console.WriteLine("[41] Testing Pure-Image Grid Mode (Settings Persistence, Zero-Footer Tile Height & Translucent Hover Summary)...");
                IngestSettings pureDef = IngestSettings.CreateDefault();
                Assert(!pureDef.PureImageGridMode, "Default PureImageGridMode must be false");
                string legacyPureJson = Path.Combine(testRoot, "legacy_pure.json");
                File.WriteAllText(legacyPureJson, "{\"SettingsVersion\":3,\"DarkTheme\":false}");
                IngestSettings loadedPure = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyPureJson);
                Assert(!loadedPure.PureImageGridMode, "Legacy settings missing PureImageGridMode must default to false");
                loadedPure.PureImageGridMode = true;
                PuddingIngest.Core.SettingsStore.SaveToFile(loadedPure, legacyPureJson);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(legacyPureJson).PureImageGridMode,
                    "PureImageGridMode=true must persist across save/reload");

                double pureH32 = VirtualizingTilePanel.ComputePureImageTileHeight(tileW1080, false, 1.5);
                double pureH169 = VirtualizingTilePanel.ComputePureImageTileHeight(tileW1080, false, 16.0 / 9.0);
                Assert(Math.Abs(pureH32 - Math.Ceiling(thumbH32 + 8.6)) < 0.01
                    && Math.Abs(pureH169 - Math.Ceiling(thumbH169 + 8.6)) < 0.01,
                    "Pure-image tile height must equal thumbHeight + exact 8.6px chrome with zero footer overhead");
                Assert(scanned8kNev.PureImageHoverSummary.Contains("NEV")
                    && scanned8kNev.PureImageHoverSummary.Contains("8K 60p")
                    && scanned8kNev.PureImageHoverSummary.Contains("0:05"),
                    "PureImageHoverSummary for 8K NEV mismatch: " + scanned8kNev.PureImageHoverSummary);
                Assert(scanned1080Proxy.PureImageHoverSummary.Contains("MP4 代理")
                    && scanned1080Proxy.PureImageHoverSummary.Contains("1080p 60p"),
                    "PureImageHoverSummary for paired MP4 proxy mismatch: " + scanned1080Proxy.PureImageHoverSummary);

                // Compact disk-space formatting: >=100 uses 1 decimal place, <100 keeps up to 2 decimal places
                const long OneGiB = 1024L * 1024L * 1024L;
                Assert(FormatUtilities.FormatCompactBytes((long)Math.Round(200.54 * OneGiB)) == "200.5 GB",
                    "Expected 200.54 GiB -> '200.5 GB', got: " + FormatUtilities.FormatCompactBytes((long)Math.Round(200.54 * OneGiB)));
                Assert(FormatUtilities.FormatCompactBytes((long)Math.Round(270.44 * OneGiB)) == "270.4 GB",
                    "Expected 270.44 GiB -> '270.4 GB', got: " + FormatUtilities.FormatCompactBytes((long)Math.Round(270.44 * OneGiB)));
                Assert(FormatUtilities.FormatCompactBytes((long)Math.Round(67.99 * OneGiB)) == "67.99 GB",
                    "Expected 67.99 GiB -> '67.99 GB', got: " + FormatUtilities.FormatCompactBytes((long)Math.Round(67.99 * OneGiB)));
                Assert(FormatUtilities.FormatCompactBytes((long)Math.Round(1.65 * OneGiB)) == "1.65 GB",
                    "Expected 1.65 GiB -> '1.65 GB', got: " + FormatUtilities.FormatCompactBytes((long)Math.Round(1.65 * OneGiB)));
                Assert(FormatUtilities.FormatCompactBytes((long)Math.Round(1023.96 * OneGiB)) == "1 TB",
                    "Expected 1023.96 GiB -> '1 TB', got: " + FormatUtilities.FormatCompactBytes((long)Math.Round(1023.96 * OneGiB)));

                // Tri-state SubFilterState: left-click include (single + Ctrl multi + re-click toggle), right-click multi-exclude, 'all' reset
                SubFilterState sf = new SubFilterState();
                Assert(sf.IsAll && sf.GetPillState("all") == "included" && sf.GetPillState("Standard") == "normal" && sf.Matches("Standard") && sf.Matches("PixelShift"),
                    "SubFilterState initial state must be All");
                sf.LeftClick("PixelShift", false);
                Assert(!sf.IsAll && sf.GetPillState("all") == "normal" && sf.GetPillState("PixelShift") == "included" && sf.Matches("PixelShift") && !sf.Matches("Standard"),
                    "LeftClick PixelShift must include only PixelShift");
                sf.LeftClick("PixelShift", false);
                Assert(sf.IsAll && sf.GetPillState("all") == "included",
                    "Re-clicking sole included pill must toggle back to All");
                sf.LeftClick("Standard", false);
                sf.LeftClick("FocusShift", true);
                Assert(sf.IncludedCount == 2 && sf.Matches("Standard") && sf.Matches("FocusShift") && !sf.Matches("PixelShift"),
                    "Ctrl+LeftClick additive include must match Standard + FocusShift only");
                Assert(!sf.RightClick("all"), "RightClick on 'all' must be a no-op");
                Assert(sf.RightClick("PixelShift") && sf.IncludedCount == 0 && sf.ExcludedCount == 1
                    && sf.GetPillState("all") == "normal" && sf.GetPillState("PixelShift") == "excluded"
                    && !sf.Matches("PixelShift") && sf.Matches("Standard") && sf.Matches("FocusShift"),
                    "RightClick PixelShift must enter exclude mode and hide only PixelShift");
                Assert(sf.RightClick("FocusShift") && sf.ExcludedCount == 2
                    && sf.GetPillState("PixelShift") == "excluded" && sf.GetPillState("FocusShift") == "excluded"
                    && !sf.Matches("PixelShift") && !sf.Matches("FocusShift") && sf.Matches("Standard"),
                    "Second RightClick must accumulate multi-exclude");
                Assert(sf.RightClick("PixelShift") && sf.ExcludedCount == 1 && sf.Matches("PixelShift") && !sf.Matches("FocusShift"),
                    "Re-RightClick on excluded pill must remove only that exclusion");
                sf.LeftClick("all", false);
                Assert(sf.IsAll && sf.ExcludedCount == 0 && sf.GetPillState("all") == "included" && sf.Matches("FocusShift"),
                    "LeftClick 'all' must reset all include and exclude filters");

                Console.WriteLine("[42] Testing Multi-Card Ingest Phase 1 (Parallel Scan, Smart Camera/Card Grouping, Preflight & Settings)...");
                // 42a. Settings persistence & legacy default ("camera" — flat for same camera, auto-split for multi-camera)
                IngestSettings msDef = IngestSettings.CreateDefault();
                Assert(msDef.MultiSourceSplitMode == "camera", "Default MultiSourceSplitMode must be 'camera'");
                string legacyMsJson = Path.Combine(testRoot, "legacy_ms.json");
                File.WriteAllText(legacyMsJson, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings msLoaded = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyMsJson);
                Assert(msLoaded.MultiSourceSplitMode == "camera", "Legacy settings missing MultiSourceSplitMode must default to 'camera'");
                msLoaded.MultiSourceSplitMode = "card";
                PuddingIngest.Core.SettingsStore.SaveToFile(msLoaded, legacyMsJson);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(legacyMsJson).MultiSourceSplitMode == "card",
                    "MultiSourceSplitMode='card' must persist across save/reload");

                // 42b. Source entry disambiguation when two cards share identical volume labels
                List<DriveSourceInfo> fakeDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"E:\", VolumeName = "NIKON Z8", DisplayLabel = "E:\\ NIKON Z8", IsRemovable = true },
                    new DriveSourceInfo { Path = @"F:\", VolumeName = "NIKON Z8", DisplayLabel = "F:\\ NIKON Z8", IsRemovable = true }
                };
                List<IngestSourceEntry> builtDrives = IngestSourceEntry.BuildEntries(new List<string> { @"E:\", @"F:\", @"E:\" }, fakeDrives);
                Assert(builtDrives.Count == 2 && builtDrives[0].CardFolderName == "E_NIKON Z8" && builtDrives[1].CardFolderName == "F_NIKON Z8",
                    string.Format("Expected disambiguated card folders E_NIKON Z8 / F_NIKON Z8, got {0} / {1}",
                        builtDrives.Count > 0 ? builtDrives[0].CardFolderName : "?",
                        builtDrives.Count > 1 ? builtDrives[1].CardFolderName : "?"));

                // 42c. Smart MultiSourceSplitMode routing: same camera stays flat; 2 cameras split; card mode splits only when >=2 cards
                MediaItem mCamA = new MediaItem
                {
                    Category = MediaCategories.NEF,
                    FileName = "DSC_0001.NEF",
                    CameraModel = "NIKON Z 8",
                    SourceFolderName = "CardA",
                    ShootTime = new DateTime(2026, 6, 6, 10, 0, 0)
                };
                MediaItem mCamB = new MediaItem
                {
                    Category = MediaCategories.NEF,
                    FileName = "DSC_0002.NEF",
                    CameraModel = "NIKON Z R",
                    SourceFolderName = "CardB",
                    ShootTime = new DateTime(2026, 6, 6, 10, 5, 0)
                };
                MediaItem mCamUnknown = new MediaItem
                {
                    Category = MediaCategories.NEV,
                    FileName = "CLIP_001.NEV",
                    CameraModel = "",
                    SourceFolderName = "CardB",
                    ShootTime = new DateTime(2026, 6, 6, 10, 6, 0)
                };
                IngestRules rSameCam = new IngestRules { MultiSourceSplitMode = "camera", ActiveSourceCount = 2, ActiveDistinctCameraCount = 1 };
                Assert(!rSameCam.ShouldSplitByCamera && mCamA.GetTargetRelativePath(rSameCam) == @"NEF\DSC_0001.NEF",
                    "Same camera across 2 cards in 'camera' mode must stay flat without camera subfolder, got: " + mCamA.GetTargetRelativePath(rSameCam));

                IngestRules rDiffCam = new IngestRules { MultiSourceSplitMode = "camera", ActiveSourceCount = 2, ActiveDistinctCameraCount = 2 };
                Assert(rDiffCam.ShouldSplitByCamera
                    && mCamA.GetTargetRelativePath(rDiffCam) == @"NIKON Z 8\NEF\DSC_0001.NEF"
                    && mCamB.GetTargetRelativePath(rDiffCam) == @"NIKON Z R\NEF\DSC_0002.NEF"
                    && mCamUnknown.GetTargetRelativePath(rDiffCam) == @"未标注机型\NEV\CLIP_001.NEV",
                    "2 distinct cameras in 'camera' mode must split by camera model");

                IngestRules rSingleCard = new IngestRules { MultiSourceSplitMode = "card", ActiveSourceCount = 1, ActiveDistinctCameraCount = 2 };
                Assert(!rSingleCard.ShouldSplitByCard && mCamA.GetTargetRelativePath(rSingleCard) == @"NEF\DSC_0001.NEF",
                    "Single source in 'card' mode must stay flat without card subfolder");

                IngestRules rTwoCardsDate = new IngestRules { MultiSourceSplitMode = "card", ActiveSourceCount = 2, ActiveDistinctCameraCount = 1, SplitByShootDate = true, DateFormatStyle = "dash_pad" };
                Assert(rTwoCardsDate.ShouldSplitByCard
                    && mCamA.GetTargetRelativePath(rTwoCardsDate) == @"2026-06-06\CardA\NEF\DSC_0001.NEF"
                    && mCamB.GetTargetRelativePath(rTwoCardsDate) == @"2026-06-06\CardB\NEF\DSC_0002.NEF",
                    "2 cards + SplitByShootDate must nest Date\\Card\\Category, got: " + mCamA.GetTargetRelativePath(rTwoCardsDate));

                IngestRules rMerge = new IngestRules { MultiSourceSplitMode = "none", ActiveSourceCount = 2, ActiveDistinctCameraCount = 2 };
                Assert(!rMerge.ShouldSplitByCamera && !rMerge.ShouldSplitByCard && mCamA.GetTargetRelativePath(rMerge) == @"NEF\DSC_0001.NEF",
                    "Merge ('none') mode must stay flat even with 2 cameras and 2 cards");

                // 42c-extra: Clean camera display formatting (Nikon Z Roman numerals + generic fallback) & selected-only distinct camera counting
                Assert(FormatUtilities.FormatCameraModelDisplay("NIKON Z6_3") == "Nikon Z6III"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z 7_2") == "Nikon Z7II"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z 6_2") == "Nikon Z6II"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z 50_2") == "Nikon Z50II"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z 8") == "Nikon Z8"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z f") == "Nikon Zf"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z fc") == "Nikon Zfc"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON ZR") == "Nikon ZR"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z R") == "Nikon ZR"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON Z8_2") == "Nikon Z8II"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON CORPORATION Z 6_3") == "Nikon Z6III"
                    && FormatUtilities.FormatCameraModelDisplay("NIKON COOLPIX_P1000") == "Nikon COOLPIX P1000"
                    && FormatUtilities.FormatCameraModelDisplay("SONY ILCE-7M4") == "Sony ILCE-7M4"
                    && FormatUtilities.FormatCameraModelDisplay("RED V-RAPTOR 8K VV") == "RED V-RAPTOR 8K VV"
                    && FormatUtilities.FormatCameraModelDisplay("CUSTOM_CAM_1") == "CUSTOM CAM 1",
                    "FormatCameraModelDisplay must format Nikon Z Roman numerals and cleanly fall back for unlisted cameras");

                List<MediaItem> selCamItems = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, FileName = "A.NEF", CameraModel = "NIKON Z6_3", IsSelected = true },
                    new MediaItem { Category = MediaCategories.NEF, FileName = "B.NEF", CameraModel = "NIKON Z 7_2", IsSelected = false },
                    new MediaItem { Category = MediaCategories.NEV, FileName = "C.NEV", CameraModel = "NIKON ZR", IsSelected = false }
                };
                Assert(MediaScanner.CountDistinctCameraModels(selCamItems, false, false) == 3
                    && MediaScanner.CountDistinctCameraModels(selCamItems, true, false) == 1,
                    "Selected-only camera counting must report 1 when only 1 of 3 cameras is checked");
                selCamItems[2].IsSelected = true;
                Assert(MediaScanner.CountDistinctCameraModels(selCamItems, true, false) == 2,
                    "Selected-only camera counting must report 2 when 2 of 3 cameras are checked");

                // 42d. Parallel MediaScanner.ScanMultiple + Preflight EvaluateMultiple + SafeCopier card-split copy
                string multiRoot = Path.Combine(testRoot, "multi_card_e2e");
                string cardADir = Path.Combine(multiRoot, "Card_CFX");
                string cardBDir = Path.Combine(multiRoot, "Card_SD");
                Directory.CreateDirectory(cardADir);
                Directory.CreateDirectory(cardBDir);
                File.WriteAllBytes(Path.Combine(cardADir, "ZZR_0001.JPG"), MakeSyntheticSolidJpeg(32, 24, 180, 90, 40));
                File.WriteAllBytes(Path.Combine(cardBDir, "ZZR_0001.JPG"), MakeSyntheticSolidJpeg(32, 24, 40, 120, 200));
                File.WriteAllBytes(Path.Combine(cardBDir, "ZZR_0002.JPG"), MakeSyntheticSolidJpeg(32, 24, 60, 180, 80));

                List<IngestSourceEntry> e2eSources = IngestSourceEntry.BuildEntries(new List<string> { cardADir, cardBDir }, null);
                IngestRules cardSplitRules = new IngestRules { MultiSourceSplitMode = "card" };
                MultiScanResult msr = MediaScanner.ScanMultiple(e2eSources, cardSplitRules, CancellationToken.None, null);
                Assert(msr.Merged.Items.Count == 3 && msr.Sources.Count == 2
                    && msr.PerSourceItems[e2eSources[0].RootPath].Count == 1
                    && msr.PerSourceItems[e2eSources[1].RootPath].Count == 2,
                    "ScanMultiple must scan both sources in parallel and track PerSourceItems accurately");
                Assert(msr.Merged.Items.Any(x => x.TargetRelativePathPreview == @"Card_CFX\JPG\ZZR_0001.JPG")
                    && msr.Merged.Items.Any(x => x.TargetRelativePathPreview == @"Card_SD\JPG\ZZR_0001.JPG"),
                    "ScanMultiple must populate card-split TargetRelativePathPreview on all items");

                // Preflight catches overlap on source #2 even when source #1 does not overlap
                PreflightCheckReport pfMulti = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { cardADir, cardBDir },
                    Path.Combine(cardBDir, "SubTarget"),
                    "", false, msr.Merged.Items, null, null);
                Assert(pfMulti.HasBlockingError && pfMulti.PrimarySourceOverlap == PathOverlapKind.TargetInsideSource,
                    "EvaluateMultiple must detect overlap against any active source directory");

                // Execute SafeCopier with card-split rules -> both same-named ZZR_0001.JPG copied into separate card dirs cleanly
                string multiTarget = Path.Combine(multiRoot, "Out_ByCard");
                cardSplitRules.ActiveSourceCount = 2;
                CopyExecutionResult multiCopyRes = new SafeCopier().Execute(
                    msr.Merged.Items, multiTarget, null, "copy", "strict", false, cardSplitRules, CancellationToken.None, null, null);
                Assert(multiCopyRes.Succeeded && multiCopyRes.SuccessCount == 3
                    && File.Exists(Path.Combine(multiTarget, @"Card_CFX\JPG\ZZR_0001.JPG"))
                    && File.Exists(Path.Combine(multiTarget, @"Card_SD\JPG\ZZR_0001.JPG"))
                    && File.Exists(Path.Combine(multiTarget, @"Card_SD\JPG\ZZR_0002.JPG")),
                    "SafeCopier multi-card card-split archive must write all 3 files to isolated card subfolders");

                Console.WriteLine("[43] Testing Multi-Card Ingest Phase 2 (Target Media Scheduler, Atomic Path Reservation, Concurrent Dual-Dest Copy & Error Isolation)...");
                // 43a. MultiCardIoMode setting defaults, normalization, legacy load & ToRules()
                Assert(msDef.MultiCardIoMode == "auto", "Default MultiCardIoMode must be 'auto'");
                Assert(IngestSettings.NormalizeMultiCardIoMode("concurrent") == "parallel"
                    && IngestSettings.NormalizeMultiCardIoMode("serial") == "sequential"
                    && IngestSettings.NormalizeMultiCardIoMode("bogus") == "auto",
                    "NormalizeMultiCardIoMode must canonicalize aliases and unknown values safely");
                string legacyIoJson = Path.Combine(testRoot, "legacy_io.json");
                File.WriteAllText(legacyIoJson, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings ioLoaded = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyIoJson);
                Assert(ioLoaded.MultiCardIoMode == "auto", "Legacy settings missing MultiCardIoMode must default to 'auto'");
                ioLoaded.MultiCardIoMode = "parallel";
                PuddingIngest.Core.SettingsStore.SaveToFile(ioLoaded, legacyIoJson);
                IngestSettings ioReloaded = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyIoJson);
                Assert(ioReloaded.MultiCardIoMode == "parallel" && ioReloaded.ToRules().MultiCardIoMode == "parallel",
                    "MultiCardIoMode must persist and flow into IngestRules");

                // 43b. DriveService.DecideMultiCardConcurrency truth table & live hardware probe sanity
                string schedSummary;
                Assert(DriveService.DecideMultiCardConcurrency("auto", 1, StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, out schedSummary) == 1,
                    "Single physical source must always schedule 1 worker");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 2, StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, out schedSummary) == 2,
                    "Auto + 2 sources + SSD target must schedule 2 concurrent workers");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 5, StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, out schedSummary) == DriveService.MaxMultiCardWorkers,
                    "Auto + 5 sources + SSD target must cap at MaxMultiCardWorkers (3)");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 2, StorageMediaKind.Ssd, true, StorageMediaKind.Ssd, out schedSummary) == 2,
                    "Auto + dual SSD targets must schedule 2 concurrent workers");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 2, StorageMediaKind.Ssd, true, StorageMediaKind.Hdd, out schedSummary) == 1,
                    "Auto + SSD primary + HDD secondary must downgrade to 1 sequential worker");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 3, StorageMediaKind.Hdd, false, StorageMediaKind.Unknown, out schedSummary) == 1,
                    "Auto + HDD primary must downgrade to 1 sequential worker");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 2, StorageMediaKind.Network, false, StorageMediaKind.Unknown, out schedSummary) == 1,
                    "Auto + Network target must downgrade to 1 sequential worker");
                Assert(DriveService.DecideMultiCardConcurrency("auto", 2, StorageMediaKind.Unknown, false, StorageMediaKind.Unknown, out schedSummary) == 1,
                    "Auto + Unknown target media must conservatively stay at 1 worker");
                Assert(DriveService.DecideMultiCardConcurrency("parallel", 4, StorageMediaKind.Hdd, true, StorageMediaKind.Hdd, out schedSummary) == DriveService.MaxMultiCardWorkers,
                    "Explicit 'parallel' mode must honor concurrent workers up to cap");
                Assert(DriveService.DecideMultiCardConcurrency("sequential", 3, StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, out schedSummary) == 1,
                    "Explicit 'sequential' mode must force 1 worker even on SSD");
                StorageMediaKind hostMediaKind = DriveService.QueryStorageMediaKind(testRoot);
                string hostPhysKey = DriveService.GetPhysicalDeviceGroupKey(testRoot);
                Assert(!string.IsNullOrWhiteSpace(hostPhysKey) && !string.IsNullOrWhiteSpace(DriveService.FormatStorageMediaKind(hostMediaKind)),
                    "Live storage media & physical disk group queries must succeed cleanly on host volume");

                // 43c. Concurrent 3-card dual-destination stress test with colliding filenames, paired WAVs & pre-existing dedup
                string p2Root = Path.Combine(testRoot, "multi_card_p2");
                string[] p2Cards = new string[]
                {
                    Path.Combine(p2Root, "Card1_CFX"),
                    Path.Combine(p2Root, "Card2_SD"),
                    Path.Combine(p2Root, "Card3_CFX")
                };
                string p2PriOut = Path.Combine(p2Root, "Out_Pri");
                string p2SecOut = Path.Combine(p2Root, "Out_Sec");
                Directory.CreateDirectory(Path.Combine(p2PriOut, "JPG"));
                Directory.CreateDirectory(Path.Combine(p2SecOut, "JPG"));

                byte[] preExistBytes = new byte[65536];
                for (int bIdx = 0; bIdx < preExistBytes.Length; bIdx++) preExistBytes[bIdx] = (byte)((bIdx * 13 + 7) & 0xFF);
                File.WriteAllBytes(Path.Combine(p2PriOut, @"JPG\PREEXIST_DUP.JPG"), preExistBytes);
                File.WriteAllBytes(Path.Combine(p2SecOut, @"JPG\PREEXIST_DUP.JPG"), preExistBytes);

                List<MediaItem> p2Items = new List<MediaItem>();
                Dictionary<string, int> expectedJpgHashCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Dictionary<string, int> expectedWavHashCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                for (int cIdx = 0; cIdx < p2Cards.Length; cIdx++)
                {
                    Directory.CreateDirectory(p2Cards[cIdx]);
                    string cardLabel = string.Format("Card_{0}", cIdx + 1);

                    // 6 same-named colliding files per card -> 18 distinct files racing into the exact same JPG folder!
                    for (int fIdx = 1; fIdx <= 6; fIdx++)
                    {
                        string fname = string.Format("COLLIDE_{0:00}.JPG", fIdx);
                        string fpath = Path.Combine(p2Cards[cIdx], fname);
                        byte[] payload = new byte[196608]; // 192 KB each -> genuine concurrent overlap
                        byte seed = (byte)(cIdx * 53 + fIdx * 11 + 3);
                        for (int p = 0; p < payload.Length; p++)
                            payload[p] = (byte)((p * 17 + seed + (p >> 8)) & 0xFF);
                        File.WriteAllBytes(fpath, payload);
                        string h = SafeCopier.ComputeSha256(fpath, CancellationToken.None);
                        expectedJpgHashCounts[h] = expectedJpgHashCounts.ContainsKey(h) ? (expectedJpgHashCounts[h] + 1) : 1;

                        MediaItem mi = new MediaItem
                        {
                            SourcePath = fpath,
                            SourceRoot = p2Cards[cIdx],
                            SourceLabel = cardLabel,
                            SourceFolderName = cardLabel,
                            FileName = fname,
                            SizeBytes = payload.Length,
                            Category = MediaCategories.JPG,
                            ShootTime = new DateTime(2026, 12, 8, 12, 0, fIdx)
                        };

                        // Add colliding paired WAVs on COLLIDE_01 across Card 1 & Card 2
                        if (fIdx == 1 && cIdx < 2)
                        {
                            string wavPath = Path.Combine(p2Cards[cIdx], "COLLIDE_01.WAV");
                            byte[] wavBytes = new byte[32768];
                            for (int p = 0; p < wavBytes.Length; p++)
                                wavBytes[p] = (byte)((p * 29 + cIdx * 97 + 5) & 0xFF);
                            File.WriteAllBytes(wavPath, wavBytes);
                            string wh = SafeCopier.ComputeSha256(wavPath, CancellationToken.None);
                            expectedWavHashCounts[wh] = expectedWavHashCounts.ContainsKey(wh) ? (expectedWavHashCounts[wh] + 1) : 1;
                            mi.PairedVoicePath = wavPath;
                            mi.PairedVoiceSizeBytes = wavBytes.Length;
                        }

                        p2Items.Add(mi);
                    }

                    // Pre-existing identical file on Card 1 & Card 2 to verify concurrent incremental dedup
                    if (cIdx < 2)
                    {
                        string dupPath = Path.Combine(p2Cards[cIdx], "PREEXIST_DUP.JPG");
                        File.WriteAllBytes(dupPath, preExistBytes);
                        p2Items.Add(new MediaItem
                        {
                            SourcePath = dupPath,
                            SourceRoot = p2Cards[cIdx],
                            SourceLabel = cardLabel,
                            SourceFolderName = cardLabel,
                            FileName = "PREEXIST_DUP.JPG",
                            SizeBytes = preExistBytes.Length,
                            Category = MediaCategories.JPG,
                            ShootTime = new DateTime(2026, 12, 8, 12, 1, 0)
                        });
                    }
                }

                IngestRules p2Rules = new IngestRules
                {
                    MultiSourceSplitMode = "none",
                    MultiCardIoMode = "parallel",
                    ActiveSourceCount = 3,
                    ActiveDistinctCameraCount = 1
                };
                bool sawConcurrentSnapshot = false;
                bool sawThreeCardBreakdown = false;
                CopyExecutionResult p2Res = new SafeCopier().Execute(
                    p2Items,
                    p2PriOut,
                    p2SecOut,
                    "copy",
                    "buffered",
                    false,
                    p2Rules,
                    CancellationToken.None,
                    delegate(CopyProgressSnapshot snap)
                    {
                        if (snap != null && snap.IsMultiCardConcurrent)
                        {
                            sawConcurrentSnapshot = true;
                            if (snap.SourceProgressList != null && snap.SourceProgressList.Count == 3)
                                sawThreeCardBreakdown = true;
                        }
                    },
                    null,
                    delegate(MediaItem it) { return it.SourceRoot; });

                Assert(p2Res.Succeeded && p2Res.ErrorCount == 0 && p2Res.SecondaryErrorCount == 0,
                    string.Format("Concurrent 3-card dual-dest copy must succeed cleanly (err={0}, secErr={1})",
                        p2Res.ErrorCount, p2Res.SecondaryErrorCount));
                Assert(p2Res.UsedConcurrentWorkers == 3,
                    "Concurrent 3-card run must report UsedConcurrentWorkers == 3, got " + p2Res.UsedConcurrentWorkers);
                Assert(p2Res.SuccessCount == 18 && p2Res.SkippedCount == 2,
                    string.Format("Expected 18 copied + 2 skipped identical, got success={0}, skipped={1}",
                        p2Res.SuccessCount, p2Res.SkippedCount));
                Assert(sawConcurrentSnapshot && sawThreeCardBreakdown,
                    "Progress snapshots during concurrent 3-card copy must report IsMultiCardConcurrent and 3-card SourceProgressList");

                // Verify zero leftover .nxpart temp files and exact SHA-256 multiset integrity on BOTH primary and secondary!
                string[] checkDirs = new string[] { Path.Combine(p2PriOut, "JPG"), Path.Combine(p2SecOut, "JPG") };
                foreach (string outJpgDir in checkDirs)
                {
                    Assert(Directory.GetFiles(outJpgDir, "*" + SafeCopier.TempPartSuffix).Length == 0,
                        "No orphaned .nxpart files may remain in " + outJpgDir);

                    string[] outJpgs = Directory.GetFiles(outJpgDir, "COLLIDE_*.JPG");
                    Assert(outJpgs.Length == 18,
                        string.Format("All 18 colliding JPGs must exist without overwrite in {0}, got {1}", outJpgDir, outJpgs.Length));
                    Dictionary<string, int> actualJpgHashes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (string f in outJpgs)
                    {
                        string fh = SafeCopier.ComputeSha256(f, CancellationToken.None);
                        actualJpgHashes[fh] = actualJpgHashes.ContainsKey(fh) ? (actualJpgHashes[fh] + 1) : 1;
                    }
                    Assert(actualJpgHashes.Count == expectedJpgHashCounts.Count,
                        "Every unique colliding JPG content hash must be preserved cleanly in " + outJpgDir);
                    foreach (KeyValuePair<string, int> kv in expectedJpgHashCounts)
                    {
                        int gotCnt;
                        Assert(actualJpgHashes.TryGetValue(kv.Key, out gotCnt) && gotCnt == kv.Value,
                            "Hash mismatch or lost colliding JPG in " + outJpgDir);
                    }

                    string[] outWavs = Directory.GetFiles(outJpgDir, "COLLIDE_01*.WAV");
                    Assert(outWavs.Length == 2,
                        string.Format("Both colliding paired WAVs must exist in {0}, got {1}", outJpgDir, outWavs.Length));
                    Dictionary<string, int> actualWavHashes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (string wf in outWavs)
                    {
                        string wh = SafeCopier.ComputeSha256(wf, CancellationToken.None);
                        actualWavHashes[wh] = actualWavHashes.ContainsKey(wh) ? (actualWavHashes[wh] + 1) : 1;
                    }
                    Assert(actualWavHashes.Count == expectedWavHashCounts.Count,
                        "Both colliding paired WAV content hashes must be preserved cleanly in " + outJpgDir);
                }

                // 43d. Per-card error isolation: Card B missing file does not abort Card A
                string isoOut = Path.Combine(p2Root, "Out_Isolation");
                List<MediaItem> isoItems = new List<MediaItem>
                {
                    p2Items[0], // valid Card 1 file
                    p2Items[1], // valid Card 1 file
                    new MediaItem
                    {
                        SourcePath = Path.Combine(p2Cards[1], "MISSING_DISCONNECTED.JPG"),
                        SourceRoot = p2Cards[1],
                        SourceLabel = "Card_2",
                        SourceFolderName = "Card_2",
                        FileName = "MISSING_DISCONNECTED.JPG",
                        SizeBytes = 4096,
                        Category = MediaCategories.JPG,
                        ShootTime = new DateTime(2026, 12, 8, 12, 5, 0)
                    }
                };
                CopyExecutionResult isoRes = new SafeCopier().Execute(
                    isoItems, isoOut, null, "copy", "buffered", false, p2Rules, CancellationToken.None, null, null,
                    delegate(MediaItem it) { return it.SourceRoot; });
                Assert(!isoRes.Succeeded && isoRes.UsedConcurrentWorkers == 2 && isoRes.SuccessCount == 2 && isoRes.ErrorCount == 1 && isoRes.FailedItems.Count == 1,
                    string.Format("Card B failure must isolate cleanly while Card A succeeds (ok={0}, err={1}, failed={2}, workers={3})",
                        isoRes.SuccessCount, isoRes.ErrorCount, isoRes.FailedItems.Count, isoRes.UsedConcurrentWorkers));

                Console.WriteLine("[44] Testing Multi-Card Fair Thumbnail Queue & Eject Menu Copy-Status Resolver...");
                // 44a. ThumbnailFairQueue worker scaling, per-source LIFO + cross-source round-robin & eviction reset
                Assert(ThumbnailFairQueue.ComputeTargetFastWorkerCount(1) == 3
                    && ThumbnailFairQueue.ComputeTargetFastWorkerCount(2) == 4
                    && ThumbnailFairQueue.ComputeTargetFastWorkerCount(3) == 6
                    && ThumbnailFairQueue.ComputeTargetFastWorkerCount(5) == 6,
                    "ThumbnailFairQueue worker scaling must produce 3/4/6/6 for 1/2/3/5 active sources");

                ThumbnailFairQueue fq = new ThumbnailFairQueue(128);
                MediaItem qa1 = new MediaItem { SourceRoot = @"G:\", FileName = "A1.NEF", ThumbnailAttempted = true };
                MediaItem qa2 = new MediaItem { SourceRoot = @"G:\", FileName = "A2.NEF", ThumbnailAttempted = true };
                MediaItem qa3 = new MediaItem { SourceRoot = @"G:\", FileName = "A3.NEF", ThumbnailAttempted = true };
                MediaItem qb1 = new MediaItem { SourceRoot = @"F:\", FileName = "B1.NEF", ThumbnailAttempted = true };
                MediaItem qb2 = new MediaItem { SourceRoot = @"F:\", FileName = "B2.NEF", ThumbnailAttempted = true };
                MediaItem qb3 = new MediaItem { SourceRoot = @"F:\", FileName = "B3.NEF", ThumbnailAttempted = true };
                fq.Enqueue(qa1); fq.Enqueue(qa2); fq.Enqueue(qa3);
                fq.Enqueue(qb1); fq.Enqueue(qb2); fq.Enqueue(qb3);
                Assert(fq.Count == 6 && fq.SourceBucketCount == 2, "Fair queue must maintain 2 source buckets with 6 total items");

                List<string> dqOrder = new List<string>();
                MediaItem dqItem;
                while (fq.TryDequeueNext(out dqItem))
                    dqOrder.Add(dqItem.FileName);
                string joinedOrder = string.Join(",", dqOrder.ToArray());
                Assert(joinedOrder == "A3.NEF,B3.NEF,A2.NEF,B2.NEF,A1.NEF,B1.NEF",
                    "Fair queue must dequeue newest per source in round-robin order, got: " + joinedOrder);

                // Eviction must drop oldest from largest bucket and reset ThumbnailAttempted = false
                ThumbnailFairQueue boundedFq = new ThumbnailFairQueue(20);
                List<MediaItem> cardAFlood = new List<MediaItem>();
                for (int i = 0; i < 20; i++)
                {
                    MediaItem m = new MediaItem { SourceRoot = @"G:\", FileName = "G_" + i + ".NEF", ThumbnailAttempted = true };
                    cardAFlood.Add(m);
                    boundedFq.Enqueue(m);
                }
                List<MediaItem> cardBItems = new List<MediaItem>();
                for (int i = 0; i < 6; i++)
                {
                    MediaItem m = new MediaItem { SourceRoot = @"F:\", FileName = "F_" + i + ".NEF", ThumbnailAttempted = true };
                    cardBItems.Add(m);
                    boundedFq.Enqueue(m);
                }
                Assert(boundedFq.Count == 20, "Bounded fair queue must enforce max capacity");
                Assert(!cardAFlood[0].ThumbnailAttempted && !cardAFlood[5].ThumbnailAttempted,
                    "Evicted oldest items from largest bucket must have ThumbnailAttempted reset to false for viewport recovery");
                Assert(cardBItems[0].ThumbnailAttempted && cardBItems[5].ThumbnailAttempted,
                    "Smaller card B bucket must NOT be wiped when card A floods queue");

                // 44b. CardEjectStatusResolver state priority & copy status labels
                CardEjectStatusInfo stUnscanned = CardEjectStatusResolver.Resolve(false, 0, null, null);
                Assert(stUnscanned.State == CardEjectArchiveState.Unscanned && stUnscanned.BadgeText == "未扫描",
                    "Unloaded drive without session status must resolve to 未扫描");

                CardEjectStatusInfo stEmptyLoaded = CardEjectStatusResolver.Resolve(true, 0, null, null);
                Assert(stEmptyLoaded.State == CardEjectArchiveState.Unscanned && stEmptyLoaded.BadgeText == "无素材",
                    "Loaded drive with 0 visible items must resolve to 无素材");

                CardEjectStatusInfo stNotCopied = CardEjectStatusResolver.Resolve(true, 88, null, new CardHistoryMatch { MatchKind = CardMatchKind.None });
                Assert(stNotCopied.State == CardEjectArchiveState.NotCopied && stNotCopied.BadgeText == "未拷贝",
                    "Loaded unarchived drive must resolve to 未拷贝");

                CardEjectStatusInfo stHistExact = CardEjectStatusResolver.Resolve(true, 88, null, new CardHistoryMatch
                {
                    MatchKind = CardMatchKind.Exact,
                    Record = new CardArchiveRecord(),
                    TotalCurrentCount = 88,
                    MatchedCount = 88
                });
                Assert(stHistExact.State == CardEjectArchiveState.Archived && stHistExact.BadgeText == "已拷完",
                    "Loaded drive with Exact history match must resolve to 已拷完");

                CardEjectStatusInfo stHistAppend = CardEjectStatusResolver.Resolve(true, 95, null, new CardHistoryMatch
                {
                    MatchKind = CardMatchKind.AppendNewFiles,
                    Record = new CardArchiveRecord(),
                    MatchedCount = 88,
                    NewFileCount = 7,
                    TotalCurrentCount = 95
                });
                Assert(stHistAppend.State == CardEjectArchiveState.Partial && stHistAppend.BadgeText == "有新增 7",
                    "Loaded drive with AppendNewFiles history match must resolve to 有新增 7");

                CardEjectStatusInfo sessArchived = new CardEjectStatusInfo
                {
                    State = CardEjectArchiveState.Archived,
                    BadgeText = "已拷完",
                    DetailText = "本次已完整归档 210 项"
                };
                CardEjectStatusInfo stSwitchedAway = CardEjectStatusResolver.Resolve(false, 0, sessArchived, null);
                Assert(stSwitchedAway.State == CardEjectArchiveState.Archived && !stSwitchedAway.IsCurrentlyLoaded && stSwitchedAway.BadgeText == "已拷完",
                    "Session-archived drive must retain 已拷完 status even after switching away to another card");

                CardEjectStatusInfo sessErr = new CardEjectStatusInfo
                {
                    State = CardEjectArchiveState.Error,
                    BadgeText = "归档异常",
                    DetailText = "有 2 项失败"
                };
                CardEjectStatusInfo stErrOverride = CardEjectStatusResolver.Resolve(true, 88, sessErr, new CardHistoryMatch
                {
                    MatchKind = CardMatchKind.Exact,
                    Record = new CardArchiveRecord()
                });
                Assert(stErrOverride.State == CardEjectArchiveState.Error && stErrOverride.BadgeText == "归档异常",
                    "Session Error status must take precedence over stale history match");

                Console.WriteLine("[45] Testing Per-Source Isolated Thumbnail Lanes, Slow-Card Throttling, Multi-Card Hot-Plug Queue & Eco Quality...");
                // 45a. ThumbnailLaneScheduler isolation & slow-card adaptive throttling
                ThumbnailLaneScheduler fastSched = new ThumbnailLaneScheduler(64, false);
                string laneCfb;
                string laneCf;
                MediaItem cfb1 = new MediaItem { SourceRoot = @"G:\", FileName = "CFB_1.NEF", ThumbnailAttempted = true };
                MediaItem cfb2 = new MediaItem { SourceRoot = @"G:\", FileName = "CFB_2.NEF", ThumbnailAttempted = true };
                MediaItem cfb3 = new MediaItem { SourceRoot = @"G:\", FileName = "CFB_3.NEF", ThumbnailAttempted = true };
                MediaItem cf1 = new MediaItem { SourceRoot = @"F:\", FileName = "CF_1.NEF", ThumbnailAttempted = true };
                MediaItem cf2 = new MediaItem { SourceRoot = @"F:\", FileName = "CF_2.NEF", ThumbnailAttempted = true };
                MediaItem cf3 = new MediaItem { SourceRoot = @"F:\", FileName = "CF_3.NEF", ThumbnailAttempted = true };

                int s1 = fastSched.Enqueue(cfb1, 2, false, out laneCfb);
                int s2 = fastSched.Enqueue(cfb2, 2, false, out laneCfb);
                int s3 = fastSched.Enqueue(cfb3, 2, false, out laneCfb);
                Assert(s1 == 1 && s2 == 1 && s3 == 0 && fastSched.GetLaneActiveWorkers(laneCfb) == 2,
                    "Fast CFB lane in 2-card mode must spawn strictly 2 dedicated workers");

                int sc1 = fastSched.Enqueue(cf1, 2, false, out laneCf);
                int sc2 = fastSched.Enqueue(cf2, 2, false, out laneCf);
                int sc3 = fastSched.Enqueue(cf3, 2, false, out laneCf);
                Assert(sc1 == 1 && sc2 == 1 && sc3 == 0 && fastSched.GetLaneActiveWorkers(laneCf) == 2,
                    "Second card lane must get its own independent workers regardless of CFB lane");

                // Simulate slow legacy CF card latency (450ms) vs fast CFB card (9ms)
                fastSched.RecordLatencyMs(laneCf, 450.0);
                fastSched.RecordLatencyMs(laneCfb, 9.0);
                Assert(fastSched.IsLaneMarkedSlow(laneCf) && !fastSched.IsLaneMarkedSlow(laneCfb),
                    "Latency monitor must flag slow legacy CF lane without affecting fast CFB lane");
                Assert(fastSched.GetAllowedWorkers(laneCf, 2, false) == 1 && fastSched.GetAllowedWorkers(laneCfb, 2, false) == 2,
                    "Slow CF lane must throttle to 1 serial worker while CFB keeps 2 dedicated workers");
                Assert(fastSched.GetAllowedWorkers(laneCfb, 2, true) == 1,
                    "Eco thumbnail mode must cap every lane to 1 worker to reduce CPU/card load");

                // Verify extra worker on slow CF lane retires cleanly (OnWorkerExit returns 0 while active goes 2->1)
                Assert(fastSched.OnWorkerExit(laneCf, 2, false) == 0 && fastSched.GetLaneActiveWorkers(laneCf) == 1,
                    "Extra worker retiring from throttled slow lane must not respawn above limit 1");

                // Verify Shell STA lane scheduler gives each card its own isolated 1-worker channel
                ThumbnailLaneScheduler shellSched = new ThumbnailLaneScheduler(32, true);
                string shG, shF;
                Assert(shellSched.Enqueue(cfb1, 2, false, out shG) == 1
                    && shellSched.Enqueue(cf1, 2, false, out shF) == 1
                    && shellSched.Enqueue(cf2, 2, false, out shF) == 0,
                    "Shell STA lane scheduler must allocate 1 isolated STA thread per card");

                // 45b. Multi-card simultaneous + consecutive hot-plug merge & dismiss lifecycle
                DriveSourceInfo hpG = new DriveSourceInfo { Path = @"G:\", VolumeName = "NIKON ZR", IsRemovable = true, HasNikonMedia = true, FreeBytes = 128L * 1024 * 1024 * 1024 };
                DriveSourceInfo hpF = new DriveSourceInfo { Path = @"F:\", VolumeName = "OLD_CF", IsRemovable = true, HasNikonMedia = true, FreeBytes = 32L * 1024 * 1024 * 1024 };
                DriveSourceInfo hpH = new DriveSourceInfo { Path = @"H:\", VolumeName = "SD_B", IsRemovable = true, HasNikonMedia = false, FreeBytes = 64L * 1024 * 1024 * 1024 };
                HashSet<string> dismissed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int addedCnt;
                // Simultaneous 2-card insertion in one tick -> BOTH preserved!
                List<DriveSourceInfo> pending = DriveService.MergePendingHotPlugDrives(
                    null,
                    new List<DriveSourceInfo> { hpG, hpF },
                    new List<DriveSourceInfo> { hpG, hpF },
                    new List<string>(),
                    dismissed,
                    out addedCnt);
                Assert(pending.Count == 2 && addedCnt == 2,
                    "Simultaneous 2-card insertion must preserve both cards instead of dropping the 2nd");

                // Consecutive 3rd card arrives while banner is still open -> grows to 3 cards!
                pending = DriveService.MergePendingHotPlugDrives(
                    pending,
                    new List<DriveSourceInfo> { hpH },
                    new List<DriveSourceInfo> { hpG, hpF, hpH },
                    new List<string>(),
                    dismissed,
                    out addedCnt);
                Assert(pending.Count == 3 && addedCnt == 1,
                    "Consecutive 3rd card arrival must append to pending banner list rather than overwriting");

                // Card F unplugged -> pruned cleanly, G and H stay
                pending = DriveService.MergePendingHotPlugDrives(
                    pending,
                    null,
                    new List<DriveSourceInfo> { hpG, hpH },
                    new List<string>(),
                    dismissed,
                    out addedCnt);
                Assert(pending.Count == 2 && pending.Any(d => d.Path == @"G:\") && pending.Any(d => d.Path == @"H:\"),
                    "Unplugged card must be pruned from pending list while remaining cards stay");

                // Dismiss G, unplug G, re-plug G -> dismissed cleared on unplug so re-plug prompts again
                dismissed.Add("G:");
                pending = DriveService.MergePendingHotPlugDrives(
                    pending, null, new List<DriveSourceInfo> { hpH }, new List<string>(), dismissed, out addedCnt);
                Assert(!dismissed.Contains("G:"), "Dismissed root must clear automatically when drive is unplugged");
                pending = DriveService.MergePendingHotPlugDrives(
                    pending, new List<DriveSourceInfo> { hpG }, new List<DriveSourceInfo> { hpH, hpG }, new List<string>(), dismissed, out addedCnt);
                Assert(pending.Count == 2 && addedCnt == 1, "Re-plugged card must prompt again cleanly");

                // 45c. ThumbnailQualityMode 4-tier ("auto" default / "high" 420px / "medium" 200px / "low" 128px), hardware baseline, per-lane auto downgrade & extraction
                Assert(IngestSettings.CreateDefault().ThumbnailQualityMode == "auto"
                    && IngestSettings.GetThumbnailDecodeEdge("auto") == 420
                    && IngestSettings.GetThumbnailDecodeEdge("high") == 420
                    && IngestSettings.GetThumbnailDecodeEdge("medium") == 200
                    && IngestSettings.GetThumbnailDecodeEdge("low") == 128
                    && IngestSettings.NormalizeThumbnailQualityMode("standard") == "high"
                    && IngestSettings.NormalizeThumbnailQualityMode("eco") == "medium"
                    && IngestSettings.NormalizeThumbnailQualityMode("lite") == "low"
                    && IngestSettings.NormalizeThumbnailQualityMode("unknown_val") == "auto",
                    "ThumbnailQualityMode 4-tier defaults, edge mapping & legacy alias migration must be accurate");

                Assert(IngestThumbnailService.DetectHardwareBaselineQualityTier(16, 32L * 1024 * 1024 * 1024) == ThumbnailQualityTier.High
                    && IngestThumbnailService.DetectHardwareBaselineQualityTier(4, 16L * 1024 * 1024 * 1024) == ThumbnailQualityTier.Medium
                    && IngestThumbnailService.DetectHardwareBaselineQualityTier(8, 8L * 1024 * 1024 * 1024) == ThumbnailQualityTier.Medium,
                    "Hardware baseline must choose High for modern PCs and Medium for <=4-core or <=8GB legacy machines");

                // Per-card auto downgrade: slow CF lane drops to Medium then Low while fast CFB lane stays High; manual 'high' stays strictly locked!
                bool newlyDown;
                fastSched.RecordLatencyMs(laneCf, 400.0); // 2nd sample -> EWMA ~432ms (>= 260ms -> Medium)
                ThumbnailQualityTier cfAutoTier1 = fastSched.ResolveEffectiveQualityTier(laneCf, "auto", ThumbnailQualityTier.High, out newlyDown);
                ThumbnailQualityTier cfbAutoTier = fastSched.ResolveEffectiveQualityTier(laneCfb, "auto", ThumbnailQualityTier.High, out newlyDown);
                Assert(cfAutoTier1 == ThumbnailQualityTier.Medium && cfbAutoTier == ThumbnailQualityTier.High,
                    "Auto mode must downgrade slow CF lane to Medium without affecting fast CFB lane");

                fastSched.RecordLatencyMs(laneCf, 1200.0);
                fastSched.RecordLatencyMs(laneCf, 1200.0); // EWMA > 650ms -> Low
                ThumbnailQualityTier cfAutoTier2 = fastSched.ResolveEffectiveQualityTier(laneCf, "auto", ThumbnailQualityTier.High, out newlyDown);
                ThumbnailQualityTier cfManualHigh = fastSched.ResolveEffectiveQualityTier(laneCf, "high", ThumbnailQualityTier.High, out newlyDown);
                Assert(cfAutoTier2 == ThumbnailQualityTier.Low && cfManualHigh == ThumbnailQualityTier.High
                    && fastSched.ShouldSuggestLowerQualityForManualHigh(laneCf),
                    "Extreme slow CF lane must drop to Low in Auto mode, stay strictly High when manually locked, and trigger non-intrusive hint");

                string ecoJson = Path.Combine(testRoot, "eco_thumb.json");
                File.WriteAllText(ecoJson, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(ecoJson).ThumbnailQualityMode == "auto",
                    "Legacy settings missing ThumbnailQualityMode must default to 'auto'");
                File.WriteAllText(ecoJson, "{\"SettingsVersion\":3,\"DarkTheme\":true,\"ThumbnailQualityMode\":\"eco\"}");
                IngestSettings ecoLoad = PuddingIngest.Core.SettingsStore.LoadFromFile(ecoJson);
                Assert(ecoLoad.ThumbnailQualityMode == "medium", "Legacy 'eco' ThumbnailQualityMode must migrate cleanly to 'medium'");
                ecoLoad.ThumbnailQualityMode = "low";
                PuddingIngest.Core.SettingsStore.SaveToFile(ecoLoad, ecoJson);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(ecoJson).ThumbnailQualityMode == "low",
                    "ThumbnailQualityMode='low' must persist across save/reload");

                string tierJpgPath = Path.Combine(testRoot, "tier_sample_600x400.jpg");
                File.WriteAllBytes(tierJpgPath, MakeSyntheticSolidJpeg(600, 400, 120, 160, 210));
                MediaItem tierMi = new MediaItem { SourcePath = tierJpgPath, FileName = "tier_sample_600x400.jpg", Category = MediaCategories.JPG };
                bool tierNeedsShell;
                ThumbnailResult hiRes = IngestThumbnailService.ExtractFastThumbnail(tierMi, 420, ThumbnailQualityTier.High, out tierNeedsShell);
                ThumbnailResult mdRes = IngestThumbnailService.ExtractFastThumbnail(tierMi, 200, ThumbnailQualityTier.Medium, out tierNeedsShell);
                ThumbnailResult loRes = IngestThumbnailService.ExtractFastThumbnail(tierMi, 128, ThumbnailQualityTier.Low, out tierNeedsShell);
                Assert(hiRes.Success && hiRes.Bitmap != null && hiRes.Bitmap.PixelWidth == 420
                    && mdRes.Success && mdRes.Bitmap != null && mdRes.Bitmap.PixelWidth == 200
                    && loRes.Success && loRes.Bitmap != null && loRes.Bitmap.PixelWidth == 128,
                    string.Format("3-tier thumbnail decode must produce exact 420/200/128 edges, got {0}/{1}/{2}",
                        hiRes.Bitmap != null ? hiRes.Bitmap.PixelWidth : 0,
                        mdRes.Bitmap != null ? mdRes.Bitmap.PixelWidth : 0,
                        loRes.Bitmap != null ? loRes.Bitmap.PixelWidth : 0));

                Console.WriteLine("[46] Testing Deleted/Emptied Target Dir Invalidation, Fallback Matching & Offline Disk Eject Safety...");
                string t46HistFile = Path.Combine(testRoot, "t46_history.json");
                string noonDir = Path.Combine(testRoot, "t46_noon_shoot");
                Directory.CreateDirectory(Path.Combine(noonDir, "NEF"));
                File.WriteAllBytes(Path.Combine(noonDir, "NEF", "DSC_0001.NEF"), new byte[] { 10, 20, 30 });

                List<MediaItem> noonItems = new List<MediaItem>
                {
                    new MediaItem { FileName = "DSC_0001.NEF", SizeBytes = 30000001, Category = MediaCategories.NEF, ModifiedUnixSeconds = 1796800100 },
                    new MediaItem { FileName = "DSC_0002.NEF", SizeBytes = 30000002, Category = MediaCategories.NEF, ModifiedUnixSeconds = 1796800110 },
                    new MediaItem { FileName = "DSC_0003.NEF", SizeBytes = 30000003, Category = MediaCategories.NEF, ModifiedUnixSeconds = 1796800120 }
                };
                List<MediaItem> eveningItems = new List<MediaItem>(noonItems);
                eveningItems.Add(new MediaItem { FileName = "DSC_0004.NEF", SizeBytes = 30000004, Category = MediaCategories.NEF, ModifiedUnixSeconds = 1796810100 });
                eveningItems.Add(new MediaItem { FileName = "DSC_0005.NEF", SizeBytes = 30000005, Category = MediaCategories.NEF, ModifiedUnixSeconds = 1796810110 });

                IngestHistoryStore.RecordBatchArchiveToFile(t46HistFile, noonItems, noonDir, "", "copy");

                // 46a. While noon target dir exists with media, both Exact and Evening Append match as VerifiedPresent
                CardHistoryMatch m46NoonLive = IngestHistoryStore.MatchCardFromFile(t46HistFile, noonItems);
                CardHistoryMatch m46EveLive = IngestHistoryStore.MatchCardFromFile(t46HistFile, eveningItems);
                Assert(m46NoonLive.MatchKind == CardMatchKind.Exact && m46NoonLive.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent,
                    "Existing archive dir must produce VerifiedPresent Exact match");
                Assert(m46EveLive.MatchKind == CardMatchKind.AppendNewFiles && m46EveLive.MatchedCount == 3 && m46EveLive.NewFileCount == 2
                    && m46EveLive.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent,
                    "Existing archive dir must produce VerifiedPresent AppendNewFiles match");

                // 46b. Delete noon target dir completely -> MUST NOT falsely claim copied (neither Exact nor Append!)
                Directory.Delete(noonDir, true);
                Assert(IngestHistoryStore.EvaluateTargetPathAvailability(noonDir) == ArchiveTargetAvailability.DeletedOrEmpty,
                    "Deleted directory on online drive must evaluate as DeletedOrEmpty");
                CardHistoryMatch m46NoonDeleted = IngestHistoryStore.MatchCardFromFile(t46HistFile, noonItems);
                CardHistoryMatch m46EveDeleted = IngestHistoryStore.MatchCardFromFile(t46HistFile, eveningItems);
                Assert(m46NoonDeleted.MatchKind == CardMatchKind.None
                    && m46NoonDeleted.SkippedDeletedTargetDirs != null
                    && m46NoonDeleted.SkippedDeletedTargetDirs.Count == 1
                    && string.Equals(m46NoonDeleted.SkippedDeletedTargetDirs[0], noonDir, StringComparison.OrdinalIgnoreCase),
                    "Deleted target dir must suppress Exact card-copied match and record skipped dir");
                Assert(m46EveDeleted.MatchKind == CardMatchKind.None
                    && m46EveDeleted.SkippedDeletedTargetDirs != null
                    && m46EveDeleted.SkippedDeletedTargetDirs.Count == 1,
                    "Deleted target dir must suppress AppendNewFiles card-copied match on evening full-card dump");

                // 46c. Directory recreated with ONLY empty subfolders, manifests, .nxpart, and Thumbs.db -> STILL DeletedOrEmpty!
                Directory.CreateDirectory(Path.Combine(noonDir, "NEF"));
                File.WriteAllText(Path.Combine(noonDir, "NXIngest_校验清单_20261209_120000.txt"), "manifest");
                File.WriteAllText(Path.Combine(noonDir, "NXIngest_校验清单_20261209_120000.csv"), "csv");
                File.WriteAllText(Path.Combine(noonDir, "NXIngest_校验清单_20261209_120000.mhl"), "mhl");
                File.WriteAllBytes(Path.Combine(noonDir, "NEF", "DSC_0001.NEF.nxpart"), new byte[] { 1, 2 });
                File.WriteAllBytes(Path.Combine(noonDir, "Thumbs.db"), new byte[] { 3, 4 });
                Assert(IngestHistoryStore.EvaluateTargetPathAvailability(noonDir) == ArchiveTargetAvailability.DeletedOrEmpty,
                    "Manifest-only / .nxpart-only / empty-folder target dir must evaluate as DeletedOrEmpty");
                Assert(IngestHistoryStore.MatchCardFromFile(t46HistFile, eveningItems).MatchKind == CardMatchKind.None,
                    "Manifest-only target dir must NOT trigger copied-card match");

                // Restoring even a batch-renamed real media file makes it VerifiedPresent again
                File.WriteAllBytes(Path.Combine(noonDir, "NEF", "Client_Renamed_001.NEF"), new byte[] { 5, 6, 7 });
                Assert(IngestHistoryStore.EvaluateTargetPathAvailability(noonDir) == ArchiveTargetAvailability.VerifiedPresent,
                    "Target dir containing real (even renamed) media file must evaluate as VerifiedPresent");
                Assert(IngestHistoryStore.MatchCardFromFile(t46HistFile, eveningItems).MatchKind == CardMatchKind.AppendNewFiles,
                    "Restored real media file must re-enable AppendNewFiles match");

                // 46d. Fallback to older still-alive record when newer archive dir was deleted
                string deletedNewerDir = Path.Combine(testRoot, "t46_newer_deleted");
                Directory.CreateDirectory(deletedNewerDir);
                File.WriteAllBytes(Path.Combine(deletedNewerDir, "DSC_0001.NEF"), new byte[] { 1 });
                IngestHistoryStore.RecordBatchArchiveToFile(t46HistFile, noonItems, deletedNewerDir, "", "copy");
                Directory.Delete(deletedNewerDir, true);
                CardHistoryMatch m46Fallback = IngestHistoryStore.MatchCardFromFile(t46HistFile, noonItems);
                Assert(m46Fallback.MatchKind == CardMatchKind.Exact
                    && m46Fallback.Record != null
                    && string.Equals(m46Fallback.Record.TargetProjectDir, noonDir, StringComparison.OrdinalIgnoreCase)
                    && m46Fallback.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent
                    && m46Fallback.SkippedDeletedTargetDirs != null
                    && m46Fallback.SkippedDeletedTargetDirs.Any(p => string.Equals(p, deletedNewerDir, StringComparison.OrdinalIgnoreCase)),
                    "When newer archive dir is deleted, MatchCard must skip it and fall back to older still-existing copy");

                // 46e. Offline disk handling & CardEjectStatusResolver safety (must NOT show green 已拷完!)
                HashSet<char> mountedLetters = new HashSet<char>();
                foreach (DriveInfo di in DriveInfo.GetDrives())
                {
                    if (!string.IsNullOrEmpty(di.Name))
                        mountedLetters.Add(char.ToUpperInvariant(di.Name[0]));
                }
                char freeLetter = '\0';
                for (char c = 'Z'; c >= 'G'; c--)
                {
                    if (!mountedLetters.Contains(c)) { freeLetter = c; break; }
                }
                if (freeLetter != '\0')
                {
                    string offlineDir = freeLetter + @":\OfflineBackup\2026-12-09_Shoot";
                    Assert(IngestHistoryStore.EvaluateTargetPathAvailability(offlineDir) == ArchiveTargetAvailability.TargetDiskOffline,
                        "Unmounted drive letter must evaluate as TargetDiskOffline");

                    string offlineOnlyHist = Path.Combine(testRoot, "t46_offline_only.json");
                    IngestHistoryStore.RecordBatchArchiveToFile(offlineOnlyHist, noonItems, offlineDir, "", "copy");
                    CardHistoryMatch m46Offline = IngestHistoryStore.MatchCardFromFile(offlineOnlyHist, noonItems);
                    Assert(m46Offline.MatchKind == CardMatchKind.Exact
                        && m46Offline.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline,
                        "Offline-disk record must match with TargetAvailability=TargetDiskOffline");

                    CardEjectStatusInfo stOffline = CardEjectStatusResolver.Resolve(true, 3, null, m46Offline);
                    Assert(stOffline.State == CardEjectArchiveState.Partial && stOffline.BadgeText == "原盘离线",
                        "Offline-disk archive must NEVER display green Archived/已拷完; expected Partial/原盘离线");

                    // Newer offline record + older verified online record -> online verified copy wins!
                    IngestHistoryStore.RecordBatchArchiveToFile(t46HistFile, noonItems, offlineDir, "", "copy");
                    CardHistoryMatch m46PreferOnline = IngestHistoryStore.MatchCardFromFile(t46HistFile, noonItems);
                    Assert(m46PreferOnline.MatchKind == CardMatchKind.Exact
                        && m46PreferOnline.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent
                        && string.Equals(m46PreferOnline.Record.TargetProjectDir, noonDir, StringComparison.OrdinalIgnoreCase),
                        "VerifiedPresent online archive must be preferred over unverified TargetDiskOffline record");
                }

                // Defensive check: DeletedOrEmpty passed directly into CardEjectStatusResolver must resolve as NotCopied
                CardEjectStatusInfo stDeletedDefensive = CardEjectStatusResolver.Resolve(true, 3, null, new CardHistoryMatch
                {
                    MatchKind = CardMatchKind.Exact,
                    Record = new CardArchiveRecord { TargetProjectDir = noonDir },
                    MatchedCount = 3,
                    TotalCurrentCount = 3,
                    TargetAvailability = ArchiveTargetAvailability.DeletedOrEmpty
                });
                Assert(stDeletedDefensive.State == CardEjectArchiveState.NotCopied && stDeletedDefensive.BadgeText == "未拷贝",
                    "DeletedOrEmpty match passed to CardEjectStatusResolver must fall back to NotCopied/未拷贝");

                Console.WriteLine("[47] Testing TargetDirectoryVerifier (Quick 64KB Head+Tail & Deep SHA-256) & SafeCopier 3-Way Duplicate Policies...");
                string t47SrcA = Path.Combine(testRoot, "t47_srcA");
                string t47SrcB = Path.Combine(testRoot, "t47_srcB");
                string t47Dst = Path.Combine(testRoot, "t47_dst");
                Directory.CreateDirectory(t47SrcA);
                Directory.CreateDirectory(t47SrcB);
                Directory.CreateDirectory(Path.Combine(t47Dst, "NEF"));
                Directory.CreateDirectory(Path.Combine(t47Dst, "OtherSub"));

                // Build a 220 KB deterministic payload (> 128 KB so head 64KB, middle, and tail 64KB are distinct!)
                byte[] t47Payload = new byte[220 * 1024];
                for (int bi = 0; bi < t47Payload.Length; bi++) t47Payload[bi] = (byte)((bi * 31 + 17) & 0xFF);
                byte[] bigTailMutated = (byte[])t47Payload.Clone();
                bigTailMutated[bigTailMutated.Length - 10] ^= 0xFF; // tail differs -> Quick MUST catch!
                byte[] bigMidMutated = (byte[])t47Payload.Clone();
                bigMidMutated[100 * 1024] ^= 0xFF; // middle differs (head & tail identical) -> Deep SHA-256 MUST catch!

                string pMatched = Path.Combine(t47SrcA, "V_MATCH.NEF");
                string pMissing = Path.Combine(t47SrcA, "V_MISS.NEF");
                string pCrossSub = Path.Combine(t47SrcA, "V_CROSS.NEF");
                string pTailBad = Path.Combine(t47SrcA, "V_TAILBAD.NEF");
                string pMidBad = Path.Combine(t47SrcA, "V_MIDBAD.NEF");
                string pSizeBad = Path.Combine(t47SrcA, "V_SIZEBAD.NEF");

                File.WriteAllBytes(pMatched, t47Payload);
                File.WriteAllBytes(pMissing, new byte[] { 1, 2, 3, 4, 5, 6, 7 });
                File.WriteAllBytes(pCrossSub, new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1 });
                File.WriteAllBytes(pTailBad, t47Payload);
                File.WriteAllBytes(pMidBad, t47Payload);
                File.WriteAllBytes(pSizeBad, t47Payload);

                // Populate target directory
                File.WriteAllBytes(Path.Combine(t47Dst, "NEF", "V_MATCH.NEF"), t47Payload);
                File.WriteAllBytes(Path.Combine(t47Dst, "OtherSub", "V_CROSS.NEF"), new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1 });
                File.WriteAllBytes(Path.Combine(t47Dst, "NEF", "V_TAILBAD.NEF"), bigTailMutated);
                File.WriteAllBytes(Path.Combine(t47Dst, "NEF", "V_MIDBAD.NEF"), bigMidMutated);
                File.WriteAllBytes(Path.Combine(t47Dst, "NEF", "V_SIZEBAD.NEF"), new byte[] { 42, 43, 44 });
                // Junk artifacts that MUST be ignored
                File.WriteAllText(Path.Combine(t47Dst, "NXIngest_校验清单_20261209_140000.txt"), "manifest");
                File.WriteAllBytes(Path.Combine(t47Dst, "NEF", "V_MISS.NEF.nxpart"), new byte[] { 1, 2, 3, 4, 5, 6, 7 });

                IngestRules t47Rules = new IngestRules();
                List<MediaItem> t47Items = new List<MediaItem>
                {
                    new MediaItem { SourcePath = pMatched, FileName = "V_MATCH.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = pMissing, FileName = "V_MISS.NEF", SizeBytes = 7, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = pCrossSub, FileName = "V_CROSS.NEF", SizeBytes = 9, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = pTailBad, FileName = "V_TAILBAD.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = pMidBad, FileName = "V_MIDBAD.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = pSizeBad, FileName = "V_SIZEBAD.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF }
                };

                // 47a. Quick verify (64KB head + tail): catches Missing, Matched (exact + cross-subdir), SizeBad, AND TailBad!
                TargetVerifySummary quickSum = TargetDirectoryVerifier.Verify(
                    t47Items, t47Dst, t47Rules, TargetVerifyMode.Quick, CancellationToken.None, null);
                Assert(!quickSum.WasCancelled && quickSum.TotalCount == 6
                    && quickSum.MissingCount == 1 && quickSum.MatchedCount == 3 && quickSum.ConflictCount == 2,
                    string.Format("Quick verify expected 1 missing / 3 matched / 2 conflict (tail+size), got {0}/{1}/{2}",
                        quickSum.MissingCount, quickSum.MatchedCount, quickSum.ConflictCount));
                Assert(quickSum.Items.First(x => x.Item.FileName == "V_MATCH.NEF").State == TargetVerifyState.Matched
                    && quickSum.Items.First(x => x.Item.FileName == "V_CROSS.NEF").State == TargetVerifyState.Matched
                    && quickSum.Items.First(x => x.Item.FileName == "V_MISS.NEF").State == TargetVerifyState.Missing
                    && quickSum.Items.First(x => x.Item.FileName == "V_TAILBAD.NEF").State == TargetVerifyState.Conflict
                    && quickSum.Items.First(x => x.Item.FileName == "V_SIZEBAD.NEF").State == TargetVerifyState.Conflict,
                    "Quick verify per-item classification mismatch");

                // 47b. Deep SHA-256 verify: additionally catches V_MIDBAD (middle byte bitrot)!
                TargetVerifySummary deepSum = TargetDirectoryVerifier.Verify(
                    t47Items, t47Dst, t47Rules, TargetVerifyMode.DeepSha256, CancellationToken.None, null);
                Assert(!deepSum.WasCancelled && deepSum.MissingCount == 1 && deepSum.MatchedCount == 2 && deepSum.ConflictCount == 3
                    && deepSum.Items.First(x => x.Item.FileName == "V_MIDBAD.NEF").State == TargetVerifyState.Conflict
                    && deepSum.Items.First(x => x.Item.FileName == "V_MATCH.NEF").IsDeepSha256,
                    string.Format("Deep SHA-256 verify must catch middle-byte corruption; got {0}/{1}/{2}",
                        deepSum.MissingCount, deepSum.MatchedCount, deepSum.ConflictCount));

                // 47c. SafeCopier DuplicateFilePolicy.AlwaysRename: identical file is NOT skipped and NOT overwritten -> writes _1
                string t47PolicyDst = Path.Combine(testRoot, "t47_policy_dst");
                Directory.CreateDirectory(Path.Combine(t47PolicyDst, "NEF"));
                string existingSame = Path.Combine(t47PolicyDst, "NEF", "V_MATCH.NEF");
                File.WriteAllBytes(existingSame, t47Payload);
                IngestRules renameRules = new IngestRules { DuplicatePolicy = DuplicateFilePolicy.AlwaysRename };
                CopyExecutionResult renameRes = new SafeCopier().Execute(
                    new List<MediaItem> { new MediaItem { SourcePath = pMatched, FileName = "V_MATCH.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF } },
                    t47PolicyDst, "copy", renameRules, CancellationToken.None, null, null);
                Assert(renameRes.Succeeded && renameRes.SuccessCount == 1 && renameRes.SkippedCount == 0
                    && File.Exists(existingSame) && File.Exists(Path.Combine(t47PolicyDst, "NEF", "V_MATCH_1.NEF")),
                    "AlwaysRename policy must keep existing identical file and write numbered _1 copy");

                // 47d. SafeCopier DuplicateFilePolicy.OverwriteVerified: atomically replaces ReadOnly conflicting file + protects same-batch collision!
                string ovrTarget = Path.Combine(t47PolicyDst, "NEF", "V_SIZEBAD.NEF");
                File.WriteAllBytes(ovrTarget, new byte[] { 1, 2, 3 });
                File.SetAttributes(ovrTarget, FileAttributes.ReadOnly);
                // Also test same-batch collision: two different cards with same filename DSC_COLLIDE.NEF must NOT overwrite each other!
                string colA = Path.Combine(t47SrcA, "DSC_COLLIDE.NEF");
                string colB = Path.Combine(t47SrcB, "DSC_COLLIDE.NEF");
                byte[] colBytesA = new byte[] { 11, 22, 33, 44, 55 };
                byte[] colBytesB = new byte[] { 66, 77, 88, 99, 100, 101 };
                File.WriteAllBytes(colA, colBytesA);
                File.WriteAllBytes(colB, colBytesB);
                string preExistingCollide = Path.Combine(t47PolicyDst, "NEF", "DSC_COLLIDE.NEF");
                File.WriteAllBytes(preExistingCollide, new byte[] { 0xEE });

                IngestRules ovrRules = new IngestRules { DuplicatePolicy = DuplicateFilePolicy.OverwriteVerified };
                List<MediaItem> ovrItems = new List<MediaItem>
                {
                    new MediaItem { SourcePath = pSizeBad, SourceRoot = t47SrcA, FileName = "V_SIZEBAD.NEF", SizeBytes = t47Payload.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = colA, SourceRoot = t47SrcA, FileName = "DSC_COLLIDE.NEF", SizeBytes = colBytesA.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = colB, SourceRoot = t47SrcB, FileName = "DSC_COLLIDE.NEF", SizeBytes = colBytesB.Length, Category = MediaCategories.NEF }
                };
                CopyExecutionResult ovrRes = new SafeCopier().Execute(
                    ovrItems, t47PolicyDst, "copy", ovrRules, CancellationToken.None, null, null);
                Assert(ovrRes.Succeeded && ovrRes.SuccessCount == 3 && ovrRes.SkippedCount == 0
                    && new FileInfo(ovrTarget).Length == t47Payload.Length
                    && File.ReadAllBytes(ovrTarget).SequenceEqual(t47Payload)
                    && ovrRes.Entries.Any(e => e.RelPath.EndsWith("V_SIZEBAD.NEF", StringComparison.OrdinalIgnoreCase) && e.Status == "OVERWRITTEN")
                    && File.ReadAllBytes(preExistingCollide).SequenceEqual(colBytesA)
                    && File.Exists(Path.Combine(t47PolicyDst, "NEF", "DSC_COLLIDE_1.NEF"))
                    && File.ReadAllBytes(Path.Combine(t47PolicyDst, "NEF", "DSC_COLLIDE_1.NEF")).SequenceEqual(colBytesB),
                    "OverwriteVerified must atomically replace pre-existing ReadOnly conflicts while protecting same-batch duplicate filenames via _1");

                // 47e. Concurrent multi-card OverwriteVerified must ALSO protect same-batch collision across parallel cards
                string t47ConcDst = Path.Combine(testRoot, "t47_conc_dst");
                Directory.CreateDirectory(Path.Combine(t47ConcDst, "NEF"));
                File.WriteAllBytes(Path.Combine(t47ConcDst, "NEF", "DSC_COLLIDE.NEF"), new byte[] { 0xDD });
                IngestRules concOvrRules = new IngestRules
                {
                    DuplicatePolicy = DuplicateFilePolicy.OverwriteVerified,
                    MultiCardIoMode = "parallel",
                    ActiveSourceCount = 2
                };
                List<MediaItem> concOvrItems = new List<MediaItem>
                {
                    new MediaItem { SourcePath = colA, SourceRoot = t47SrcA, SourceLabel = "CardA", FileName = "DSC_COLLIDE.NEF", SizeBytes = colBytesA.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = colB, SourceRoot = t47SrcB, SourceLabel = "CardB", FileName = "DSC_COLLIDE.NEF", SizeBytes = colBytesB.Length, Category = MediaCategories.NEF }
                };
                CopyExecutionResult concOvrRes = new SafeCopier().Execute(
                    concOvrItems, t47ConcDst, null, "copy", "strict", false, concOvrRules, CancellationToken.None, null, null,
                    delegate(MediaItem mi) { return mi.SourceRoot; });
                string cDst0 = Path.Combine(t47ConcDst, "NEF", "DSC_COLLIDE.NEF");
                string cDst1 = Path.Combine(t47ConcDst, "NEF", "DSC_COLLIDE_1.NEF");
                Assert(concOvrRes.Succeeded && concOvrRes.SuccessCount == 2 && File.Exists(cDst0) && File.Exists(cDst1),
                    "Concurrent OverwriteVerified must overwrite pre-existing file and keep both same-batch colliding cards as DSC_COLLIDE & DSC_COLLIDE_1");
                long sumConcLen = new FileInfo(cDst0).Length + new FileInfo(cDst1).Length;
                Assert(sumConcLen == colBytesA.Length + colBytesB.Length,
                    "Concurrent OverwriteVerified must preserve complete data from both colliding cards without losing either");

                Console.WriteLine("[48] Testing Direct Target Dir Mode, Isolated Recent Dirs, Root Guard & Compact Source Dir Display...");
                DateTime t48Date = new DateTime(2026, 12, 9);
                string byDateResolved = FolderNaming.ResolveArchiveMainDir(@"D:\Archive", false, t48Date, "Wedding", "dash_pad");
                string directResolved = FolderNaming.ResolveArchiveMainDir(@"D:\Archive\2026-12-08_Wedding\", true, t48Date, "IgnoredLoc", "dash_pad");
                string directRootResolved = FolderNaming.ResolveArchiveMainDir(@"D:\", true, t48Date, "", "dash_pad");
                Assert(string.Equals(byDateResolved, @"D:\Archive\2026-12-09_Wedding", StringComparison.OrdinalIgnoreCase),
                    "By-date mode must append formatted date+location subfolder, got " + byDateResolved);
                Assert(string.Equals(directResolved, @"D:\Archive\2026-12-08_Wedding", StringComparison.OrdinalIgnoreCase),
                    "Direct mode must preserve exact target folder without appending date subfolder, got " + directResolved);
                Assert(string.Equals(directRootResolved, @"D:\", StringComparison.OrdinalIgnoreCase),
                    "Direct mode on drive root must keep clean trailing backslash, got " + directRootResolved);
                Assert(FolderNaming.IsVolumeOrShareRoot(@"D:\")
                    && FolderNaming.IsVolumeOrShareRoot(@"D:")
                    && FolderNaming.IsVolumeOrShareRoot(@"\\NAS\Media")
                    && !FolderNaming.IsVolumeOrShareRoot(@"D:\Archive\2026-12-08_Wedding")
                    && !FolderNaming.IsVolumeOrShareRoot(@"\\NAS\Media\2026-12-08_Wedding"),
                    "IsVolumeOrShareRoot must accurately distinguish drive/share roots from project subdirectories");

                // 48b. Direct vs By-Date settings persistence & legacy deserialization isolation
                string t48SetFile = Path.Combine(testRoot, "t48_settings.json");
                File.WriteAllText(t48SetFile, "{\"SettingsVersion\":3,\"TargetRootDir\":\"D:\\\\Archive\",\"SecondaryRootDir\":\"E:\\\\Backup\"}");
                IngestSettings t48Legacy = PuddingIngest.Core.SettingsStore.LoadFromFile(t48SetFile);
                Assert(t48Legacy.DirectTargetDir == "" && t48Legacy.DirectSecondaryDir == ""
                    && t48Legacy.RecentDirectTargetDirs != null && t48Legacy.RecentDirectSecondaryDirs != null,
                    "Legacy settings missing direct-target fields must deserialize cleanly with empty defaults");
                t48Legacy.DirectTargetDir = @"D:\Archive\2026-12-08_Wedding";
                t48Legacy.DirectSecondaryDir = @"E:\Backup\2026-12-08_Wedding";
                t48Legacy.RecentDirectTargetDirs = IngestSettings.RecordRecentDirectory(t48Legacy.RecentDirectTargetDirs, t48Legacy.DirectTargetDir, 5);
                t48Legacy.RecentDirectSecondaryDirs = IngestSettings.RecordRecentDirectory(t48Legacy.RecentDirectSecondaryDirs, t48Legacy.DirectSecondaryDir, 5);
                PuddingIngest.Core.SettingsStore.SaveToFile(t48Legacy, t48SetFile);
                IngestSettings t48Reload = PuddingIngest.Core.SettingsStore.LoadFromFile(t48SetFile);
                Assert(t48Reload.TargetRootDir == @"D:\Archive"
                    && t48Reload.DirectTargetDir == @"D:\Archive\2026-12-08_Wedding"
                    && t48Reload.DirectSecondaryDir == @"E:\Backup\2026-12-08_Wedding"
                    && t48Reload.RecentDirectTargetDirs.Count == 1
                    && t48Reload.RecentDirectSecondaryDirs.Count == 1,
                    "Direct target paths and recent lists must persist independently without overwriting By-Date roots");

                // 48c. Compact source directory display (omits filename + middle-ellipsizes deep paths while preserving error text)
                string shortDir = FormatUtilities.FormatCompactDirectoryPath(@"G:\DCIM\100NCZ_8\ZZ8_1304.NEF", 34);
                string deepDir = FormatUtilities.FormatCompactDirectoryPath(@"C:\Users\User\AppData\Local\Temp\Shoot\DCIM\100NCZ_8\ZZ8_1304.NEF", 34);
                Assert(shortDir == @"G:\DCIM\100NCZ_8",
                    "Short source file path must omit filename and display exact folder, got " + shortDir);
                Assert(deepDir == @"C:\...\DCIM\100NCZ_8",
                    "Deep source file path must middle-ellipsize keeping volume prefix and leaf folders, got " + deepDir);
                MediaItem t48Item = new MediaItem
                {
                    SourcePath = @"G:\DCIM\100NCZ_8\ZZ8_1304.NEF",
                    FileName = "ZZ8_1304.NEF",
                    TargetRelativePathPreview = @"NEF\ZZ8_1304.NEF"
                };
                Assert(t48Item.SourceOrErrorPreview == @"G:\DCIM\100NCZ_8"
                    && t48Item.SourcePathColumnToolTip.Contains(@"G:\DCIM\100NCZ_8\ZZ8_1304.NEF"),
                    "MediaItem.SourceOrErrorPreview must show compact dir while tooltip preserves full absolute file path");
                t48Item.HasCopyError = true;
                t48Item.StatusBadge = "失败: 磁盘已满";
                Assert(t48Item.SourceOrErrorPreview == "失败: 磁盘已满",
                    "Copy error badge must still override SourceOrErrorPreview");

                // ---------------------------------------------------------
                // 49. Dual-Segment Target Directory Favorites, Mode Isolation & Bare Drive Normalization
                // ---------------------------------------------------------
                Console.WriteLine("[49] Testing Favorite Target Directories, Toggle/Cap Semantics, Mode Isolation & Bare Drive Normalization...");
                Assert(IngestSettings.NormalizeRecentDirectoryPath(@"D:") == @"D:\",
                    "Bare drive letter D: must normalize to D:\\ rather than current working directory");
                Assert(IngestSettings.NormalizeRecentDirectoryPath(@"D:\Footage\") == @"D:\Footage",
                    "Trailing slash on non-root directory must be trimmed cleanly");

                List<string> favs = new List<string>();
                bool isFavNow;
                favs = IngestSettings.ToggleFavoriteDirectory(favs, @"D:\Footage\", 3, out isFavNow);
                Assert(isFavNow && favs.Count == 1 && favs[0] == @"D:\Footage",
                    "First favorite must be added and normalized");
                favs = IngestSettings.ToggleFavoriteDirectory(favs, @"E:\SSD_Backup", 3, out isFavNow);
                favs = IngestSettings.ToggleFavoriteDirectory(favs, @"\\NAS\Archive\", 3, out isFavNow);
                Assert(isFavNow && favs.Count == 3 && favs[0] == @"D:\Footage" && favs[1] == @"E:\SSD_Backup",
                    "Favorites must preserve user-pinned order when appending");
                Assert(IngestSettings.IsDirectoryInList(favs, @"d:\footage\"),
                    "IsDirectoryInList must match case-insensitively and ignore trailing slash");

                // Cap enforcement: 4th distinct dir rejected cleanly without dropping existing pins
                favs = IngestSettings.ToggleFavoriteDirectory(favs, @"F:\Overflow", 3, out isFavNow);
                Assert(!isFavNow && favs.Count == 3 && !IngestSettings.IsDirectoryInList(favs, @"F:\Overflow"),
                    "Adding beyond MaxFavoriteTargetDirs cap must be rejected cleanly");

                // Unpinning existing entry removes it cleanly even with different casing/slash
                favs = IngestSettings.ToggleFavoriteDirectory(favs, @"e:\ssd_backup\", 3, out isFavNow);
                Assert(!isFavNow && favs.Count == 2 && !IngestSettings.IsDirectoryInList(favs, @"E:\SSD_Backup"),
                    "Toggling an already-favorited directory must unpin it");

                // Persistence + Legacy JSON migration + By-Date vs Direct Favorites isolation
                string t49SetFile = Path.Combine(testRoot, "t49_favorites_settings.json");
                File.WriteAllText(t49SetFile, "{\"SettingsVersion\":3,\"TargetRootDir\":\"D:\\\\Archive\"}", Encoding.UTF8);
                IngestSettings t49Legacy = PuddingIngest.Core.SettingsStore.LoadFromFile(t49SetFile);
                Assert(t49Legacy.FavoriteTargetRootDirs != null && t49Legacy.FavoriteTargetRootDirs.Count == 0
                    && t49Legacy.FavoriteDirectTargetDirs != null && t49Legacy.FavoriteDirectTargetDirs.Count == 0,
                    "Legacy JSON without Favorite* fields must initialize empty lists cleanly");

                t49Legacy.FavoriteTargetRootDirs = IngestSettings.ToggleFavoriteDirectory(
                    t49Legacy.FavoriteTargetRootDirs, @"D:\Archive", IngestSettings.MaxFavoriteTargetDirs, out isFavNow);
                t49Legacy.FavoriteDirectTargetDirs = IngestSettings.ToggleFavoriteDirectory(
                    t49Legacy.FavoriteDirectTargetDirs, @"D:\Archive\2026-12-09_ClientA", IngestSettings.MaxFavoriteTargetDirs, out isFavNow);
                t49Legacy.RecentTargetRootDirs = IngestSettings.RecordRecentDirectory(
                    t49Legacy.RecentTargetRootDirs, @"E:\TempDisk", IngestSettings.MaxRecentTargetDirs);
                PuddingIngest.Core.SettingsStore.SaveToFile(t49Legacy, t49SetFile);

                IngestSettings t49Reload = PuddingIngest.Core.SettingsStore.LoadFromFile(t49SetFile);
                Assert(t49Reload.FavoriteTargetRootDirs.Count == 1
                    && t49Reload.FavoriteTargetRootDirs[0] == @"D:\Archive"
                    && t49Reload.FavoriteDirectTargetDirs.Count == 1
                    && t49Reload.FavoriteDirectTargetDirs[0] == @"D:\Archive\2026-12-09_ClientA",
                    "By-Date and Direct favorite directories must persist independently without mixing");

                // Clearing recent history must never touch pinned favorites
                t49Reload.RecentTargetRootDirs = new List<string>();
                Assert(t49Reload.FavoriteTargetRootDirs.Count == 1 && t49Reload.FavoriteDirectTargetDirs.Count == 1,
                    "Clearing recent history must leave favorite directories intact");

                // ---------------------------------------------------------
                // 50. Physical File Identity, Concurrent Safe-Cut Same-Path Guard & Paired WAV Same-Path Guard
                // ---------------------------------------------------------
                Console.WriteLine("[50] Testing Physical File Identity & Concurrent Safe-Cut Same-Path Guards...");
                string t50Root = Path.Combine(testRoot, "t50_samefile");
                string t50SrcA = Path.Combine(t50Root, "cardA");
                string t50SrcB = Path.Combine(t50Root, "cardB");
                string t50NefDir = Path.Combine(t50SrcA, "NEF");
                Directory.CreateDirectory(t50NefDir);
                Directory.CreateDirectory(t50SrcB);
                string t50FileA = Path.Combine(t50NefDir, "DSC_5001.NEF");
                string t50WavA = Path.Combine(t50NefDir, "DSC_5001.WAV");
                string t50FileB = Path.Combine(t50SrcB, "DSC_5002.NEF");
                File.WriteAllBytes(t50FileA, new byte[] { 1, 2, 3, 4, 5, 6 });
                File.WriteAllBytes(t50WavA, new byte[] { 7, 8, 9, 10 });
                File.WriteAllBytes(t50FileB, new byte[] { 11, 12, 13 });
                Assert(DriveService.AreSamePhysicalFile(t50FileA, Path.Combine(t50NefDir, ".", "DSC_5001.NEF")),
                    "AreSamePhysicalFile must recognize identical physical files");
                Assert(!DriveService.AreSamePhysicalFile(t50FileA, t50FileB),
                    "AreSamePhysicalFile must distinguish distinct files");

                var t50Items = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", FileName = "DSC_5001.NEF", SourcePath = t50FileA, SourceRoot = t50SrcA, SizeBytes = 6, PairedVoicePath = t50WavA },
                    new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", FileName = "DSC_5002.NEF", SourcePath = t50FileB, SourceRoot = t50SrcB, SizeBytes = 3 }
                };
                CopyExecutionResult t50CutRes = new SafeCopier().Execute(
                    t50Items, t50SrcA, null, "cut", "strict", false, new IngestRules(), CancellationToken.None, null, null,
                    delegate(MediaItem it) { return it.SourceRoot; });
                Assert(!t50CutRes.Succeeded && t50CutRes.ErrorCount >= 1 && File.Exists(t50FileA) && File.Exists(t50WavA),
                    "Concurrent Safe-Cut must block self-overwrite and NEVER delete source file or paired WAV");

                // ---------------------------------------------------------
                // 51. FILE_FLAG_NO_BUFFERING Strict Read-Back SHA-256 Equivalence
                // ---------------------------------------------------------
                Console.WriteLine("[51] Testing FILE_FLAG_NO_BUFFERING Strict Read-Back SHA-256...");
                string t51Dir = Path.Combine(testRoot, "t51_nobuf");
                Directory.CreateDirectory(t51Dir);
                int[] t51Sizes = new int[] { 0, 1, 4097, 5 * 1024 * 1024 + 123 };
                for (int si = 0; si < t51Sizes.Length; si++)
                {
                    string f = Path.Combine(t51Dir, "sz_" + t51Sizes[si] + ".bin");
                    byte[] payload = new byte[t51Sizes[si]];
                    for (int bi = 0; bi < payload.Length; bi += 97) payload[bi] = (byte)(bi & 0xFF);
                    File.WriteAllBytes(f, payload);
                    string hCached = SafeCopier.ComputeSha256(f, CancellationToken.None, null, null, false);
                    string hDirect = SafeCopier.ComputeSha256(f, CancellationToken.None, null, null, true);
                    Assert(!string.IsNullOrEmpty(hDirect) && string.Equals(hCached, hDirect, StringComparison.OrdinalIgnoreCase),
                        "No-buffering SHA-256 must match standard SHA-256 for size " + t51Sizes[si]);
                }

                // ---------------------------------------------------------
                // 52. Secondary Conflict MHL RelPath, CSV Formula Neutralization & Pudding Manifest Prefix
                // ---------------------------------------------------------
                Console.WriteLine("[52] Testing Secondary Conflict MHL Path, CSV Formula Neutralization & Pudding Manifests...");
                string t52Src = Path.Combine(testRoot, "t52_src");
                string t52Pri = Path.Combine(testRoot, "t52_pri");
                string t52Sec = Path.Combine(testRoot, "t52_sec");
                Directory.CreateDirectory(t52Src);
                Directory.CreateDirectory(t52Pri);
                Directory.CreateDirectory(Path.Combine(t52Sec, "NEF"));
                string t52FormulaSrc = Path.Combine(t52Src, "=cmd_test.NEF");
                File.WriteAllBytes(t52FormulaSrc, new byte[] { 1, 2, 3, 4, 5 });
                File.WriteAllBytes(Path.Combine(t52Sec, "NEF", "=cmd_test.NEF"), new byte[] { 9, 9, 9, 9, 9 });
                var t52Items = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", FileName = "=cmd_test.NEF", SourcePath = t52FormulaSrc, SourceRoot = t52Src, SizeBytes = 5 }
                };
                CopyExecutionResult t52Res = new SafeCopier().Execute(
                    t52Items, t52Pri, t52Sec, "copy", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t52Res.Succeeded && File.Exists(t52Res.ReportPath) && File.Exists(t52Res.CsvReportPath) && File.Exists(t52Res.MhlReportPath),
                    "Manifests must be created cleanly");
                Assert(Path.GetFileName(t52Res.ReportPath).StartsWith("Pudding_校验清单_", StringComparison.Ordinal),
                    "New manifest files must use Pudding_校验清单_ prefix");
                string t52Mhl = File.ReadAllText(t52Res.MhlReportPath, Encoding.UTF8);
                Assert(t52Mhl.IndexOf("<name>Pudding Ingest</name>", StringComparison.Ordinal) >= 0,
                    "MHL creator name must be Pudding Ingest");
                string t52Csv = File.ReadAllText(t52Res.CsvReportPath, Encoding.UTF8);
                Assert(t52Csv.IndexOf("=cmd_test", StringComparison.Ordinal) >= 0,
                    "CSV export must contain exported filename");
                // Also verify leading '=' in TargetFullPath/RelPath cell when file is at root or starts with '=':
                string t52FlatSrc = Path.Combine(t52Src, "=evil.NEF");
                File.WriteAllBytes(t52FlatSrc, new byte[] { 4, 5, 6 });
                CopyExecutionResult t52FlatRes = new SafeCopier().Execute(
                    new List<MediaItem> { new MediaItem { Category = "=evil.NEF", Subcategory = "", FileName = "=evil.NEF", SourcePath = t52FlatSrc, SourceRoot = t52Src, SizeBytes = 3 } },
                    t52Pri, null, "copy", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                string t52FlatCsv = File.ReadAllText(t52FlatRes.CsvReportPath, Encoding.UTF8);
                Assert(t52FlatCsv.IndexOf("\"'=evil.NEF", StringComparison.Ordinal) >= 0 || t52FlatCsv.IndexOf("'=evil.NEF", StringComparison.Ordinal) >= 0,
                    "CSV export must neutralize leading '=' formula cells with single quote");
                string t52CsvCheck = Path.Combine(t52Pri, "NEF", "=cmd_test.NEF");
                Assert(File.Exists(t52CsvCheck) && File.Exists(Path.Combine(t52Sec, "NEF", "=cmd_test_1.NEF")),
                    "Secondary conflict must rename to _1");
                string t52SecMhl = Path.ChangeExtension(t52Res.SecondaryReportPath, ".mhl");
                if (File.Exists(t52SecMhl))
                {
                    string secMhlText = File.ReadAllText(t52SecMhl, Encoding.UTF8);
                    Assert(secMhlText.IndexOf("NEF/=cmd_test_1.NEF", StringComparison.Ordinal) >= 0,
                        "Secondary MHL must record secondary's actual renamed relative path (_1)");
                }

                // ---------------------------------------------------------
                // 53. MediaScanner ScanErrors, RMD .RDC Preservation & Sidecar Selection
                // ---------------------------------------------------------
                Console.WriteLine("[53] Testing MediaScanner RMD RDC Preservation & Sidecar Selection...");
                string t53Root = Path.Combine(testRoot, "t53_card");
                string t53Rdc = Path.Combine(t53Root, "A001_001.RDC");
                Directory.CreateDirectory(t53Rdc);
                File.WriteAllBytes(Path.Combine(t53Rdc, "A001_001_001.R3D"), new byte[64]);
                File.WriteAllText(Path.Combine(t53Rdc, "A001_001_001.RMD"), "<rmd/>");
                File.WriteAllText(Path.Combine(t53Rdc, "A001_001_001.XMP"), "<xmp/>");
                File.WriteAllBytes(Path.Combine(t53Root, "FIRMWARE.BIN"), new byte[32]);
                ScanResult t53Scan = MediaScanner.Scan(t53Root, new IngestRules(), CancellationToken.None);
                MediaItem rmdItem = t53Scan.Items.FirstOrDefault(x => x.FileName == "A001_001_001.RMD");
                MediaItem xmpItem = t53Scan.Items.FirstOrDefault(x => x.FileName == "A001_001_001.XMP");
                MediaItem binItem53 = t53Scan.Items.FirstOrDefault(x => x.FileName == "FIRMWARE.BIN");
                Assert(rmdItem != null && rmdItem.Category == MediaCategories.R3D && rmdItem.IsSelected && rmdItem.PreserveRelDir == "A001_001.RDC",
                    "RMD inside .RDC must stay in R3D category with PreserveRelDir and IsSelected=true");
                Assert(xmpItem != null && xmpItem.Category == MediaCategories.Other && xmpItem.Subcategory == "Sidecar" && xmpItem.IsSelected,
                    "XMP sidecar must default to IsSelected=true");
                Assert(binItem53 != null && !binItem53.IsSelected,
                    "Non-media .BIN must remain IsSelected=false");

                // ---------------------------------------------------------
                // 54. History SecondaryError Exclusion, Legacy+Pudding Artifacts & AtomicFileStore
                // ---------------------------------------------------------
                Console.WriteLine("[54] Testing History SecondaryError Exclusion, Legacy+Pudding Artifacts & AtomicFileStore...");
                string t54Hist = Path.Combine(testRoot, "t54_hist.json");
                string t54Target = Path.Combine(testRoot, "t54_dst");
                Directory.CreateDirectory(t54Target);
                File.WriteAllBytes(Path.Combine(t54Target, "DSC_0001.NEF"), new byte[] { 1, 2, 3 });
                var t54Items = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, FileName = "DSC_0001.NEF", SizeBytes = 3, ModifiedUnixSeconds = 1700000000 }
                };
                IngestHistoryStore.RecordBatchArchiveToFile(t54Hist, t54Items, t54Target, @"Z:\Sec", "copy", new TransferHistoryMetadata
                {
                    SourceDir = @"E:\DCIM",
                    SuccessCount = 1,
                    ErrorCount = 0,
                    SecondaryErrorCount = 1
                });
                CardHistoryMatch t54Match = IngestHistoryStore.MatchCardFromFile(t54Hist, t54Items);
                Assert(t54Match.MatchKind == CardMatchKind.None,
                    "Batch with SecondaryErrorCount > 0 must NEVER match as Exact/copied");

                string t54ManifestOnly = Path.Combine(testRoot, "t54_manifest_only");
                Directory.CreateDirectory(t54ManifestOnly);
                File.WriteAllText(Path.Combine(t54ManifestOnly, "Pudding_校验清单_20261210_120000.txt"), "m");
                File.WriteAllText(Path.Combine(t54ManifestOnly, "NXIngest_校验清单_20261209_120000.txt"), "m");
                File.WriteAllBytes(Path.Combine(t54ManifestOnly, "old.nxbak"), new byte[] { 1 });
                Assert(IngestHistoryStore.EvaluateTargetPathAvailability(t54ManifestOnly) == ArchiveTargetAvailability.DeletedOrEmpty,
                    "Both Pudding and legacy NXIngest manifests + .nxbak must evaluate as DeletedOrEmpty");

                string t54Atomic = Path.Combine(testRoot, "t54_atomic.json");
                Assert(AtomicFileStore.WriteBytesAtomic(t54Atomic, Encoding.UTF8.GetBytes("v1"))
                    && AtomicFileStore.WriteBytesAtomic(t54Atomic, Encoding.UTF8.GetBytes("v2")),
                    "AtomicFileStore must write and atomically replace");
                File.Delete(t54Atomic);
                bool t54IoFail;
                byte[] t54BakRead = AtomicFileStore.ReadBytesSafe(t54Atomic, out t54IoFail);
                Assert(t54BakRead != null && Encoding.UTF8.GetString(t54BakRead) == "v1",
                    "AtomicFileStore must recover from .bak when primary is missing");

                // ---------------------------------------------------------
                // 55. FolderNaming Quoted Input, Control Chars & Reserved Device Names
                // ---------------------------------------------------------
                Console.WriteLine("[55] Testing FolderNaming Quoted Path, Control Chars & Reserved Device Names...");
                string t55Quoted = FolderNaming.ResolveArchiveMainDir("\"D:\\Footage\\\"", false, new DateTime(2026, 12, 10), "TestLoc", "dash_pad");
                Assert(t55Quoted == @"D:\Footage\2026-12-10_TestLoc", "Quoted path must normalize cleanly without throwing: " + t55Quoted);
                Assert(FolderNaming.ResolveArchiveMainDir("bad\t\"path*?", false, new DateTime(2026, 12, 10), "Loc", "dash_pad") == "",
                    "Invalid path must return empty string without throwing");
                Assert(TranscoderBridge.ResolveDefaultProResOutputDir("\"D:\\Footage\\2026-12-10\"", "") == @"D:\Footage\2026-12-10\ProRes",
                    "TranscoderBridge.ResolveDefaultProResOutputDir must handle quoted path safely");
                Assert(FolderNaming.SanitizeFolderName("CON", "_") == "_CON" && FolderNaming.SanitizePathSegment("NUL.MOV", "file", 180) == "_NUL.MOV",
                    "Windows reserved device names must be neutralized");
                Assert(FolderNaming.SanitizeFolderName("Cam\x01\tZ8", "_") == "CamZ8",
                    "ASCII control characters must be stripped from folder names");

                // ---------------------------------------------------------
                // 56. MediaMetadataParser DoS Guards (TIFF IFD Cap, Bounded Trak, 64-bit Overflow)
                // ---------------------------------------------------------
                Console.WriteLine("[56] Testing MediaMetadataParser DoS Guards...");
                byte[] t56EvilMov = new byte[40];
                t56EvilMov[3] = 1; // size32 = 1 (64-bit extended size)
                t56EvilMov[4] = (byte)'f'; t56EvilMov[5] = (byte)'r'; t56EvilMov[6] = (byte)'e'; t56EvilMov[7] = (byte)'e';
                for (int bi = 8; bi < 16; bi++) t56EvilMov[bi] = 0xFF; // extSize = ulong.MaxValue
                string t56MovPath = Path.Combine(testRoot, "t56_evil_64.mov");
                File.WriteAllBytes(t56MovPath, t56EvilMov);
                MovInspectionResult t56MovRes = MediaMetadataParser.InspectMovMetadata(t56MovPath, DateTime.Now);
                Assert(t56MovRes != null, "64-bit max atom size must exit cleanly without overflow");

                byte[] t56TrakSpam = new byte[1024 * 1024];
                for (int off = 0; off + 16 < t56TrakSpam.Length; off += 16)
                {
                    t56TrakSpam[off + 3] = 32;
                    t56TrakSpam[off + 4] = (byte)'t'; t56TrakSpam[off + 5] = (byte)'r'; t56TrakSpam[off + 6] = (byte)'a'; t56TrakSpam[off + 7] = (byte)'k';
                }
                string t56SpamPath = Path.Combine(testRoot, "t56_trak_spam.mov");
                using (FileStream mfs = new FileStream(t56SpamPath, FileMode.Create, FileAccess.Write))
                {
                    byte[] moovHdr = new byte[8];
                    uint msz = (uint)(t56TrakSpam.Length + 8);
                    moovHdr[0] = (byte)((msz >> 24) & 0xFF); moovHdr[1] = (byte)((msz >> 16) & 0xFF); moovHdr[2] = (byte)((msz >> 8) & 0xFF); moovHdr[3] = (byte)(msz & 0xFF);
                    moovHdr[4] = (byte)'m'; moovHdr[5] = (byte)'o'; moovHdr[6] = (byte)'o'; moovHdr[7] = (byte)'v';
                    mfs.Write(moovHdr, 0, 8);
                    mfs.Write(t56TrakSpam, 0, t56TrakSpam.Length);
                }
                System.Diagnostics.Stopwatch t56Sw = System.Diagnostics.Stopwatch.StartNew();
                MediaMetadataParser.InspectMovMetadata(t56SpamPath, DateTime.Now);
                t56Sw.Stop();
                Assert(t56Sw.ElapsedMilliseconds < 1500, "Repeated trak patterns must not cause quadratic hang: " + t56Sw.ElapsedMilliseconds + "ms");

                // ---------------------------------------------------------
                // 57. TranscoderBridge CommandLineToArgvW Quoting & Path Validation
                // ---------------------------------------------------------
                Console.WriteLine("[57] Testing TranscoderBridge Quoting & Executable Validation...");
                string quotedArgs = TranscoderBridge.BuildQuotedArgs(new string[] { "--out", @"D:\My Shoot\", "--auto-start", @"D:\A ""B""\clip.NEV" });
                Assert(quotedArgs.IndexOf("\"D:\\My Shoot\\\\\"", StringComparison.Ordinal) >= 0
                    && quotedArgs.IndexOf("\"D:\\A \\\"B\\\"\\clip.NEV\"", StringComparison.Ordinal) >= 0,
                    "BuildQuotedArgs must double trailing backslashes and escape embedded quotes: " + quotedArgs);
                string t57Bat = Path.Combine(testRoot, "evil.bat");
                File.WriteAllText(t57Bat, "@echo off");
                Assert(TranscoderBridge.ResolveTranscoderExePath(t57Bat) == null,
                    "Non-.exe configured transcoder path must be rejected");

                // ---------------------------------------------------------
                // 58. NevR3dRenamer Undo Tamper Rejection & Semicolon Path Preservation
                // ---------------------------------------------------------
                Console.WriteLine("[58] Testing NevR3dRenamer Undo Validation & Semicolon Path Preservation...");
                string t58Dir = Path.Combine(testRoot, "t58_semi;dir");
                Directory.CreateDirectory(t58Dir);
                string t58Nev = Path.Combine(t58Dir, "CLIP_01.NEV");
                File.WriteAllBytes(t58Nev, new byte[] { 1, 2, 3 });
                string t58Hist = Path.Combine(testRoot, "t58_ren_hist.json");
                NevR3dRenamer t58Renamer = new NevR3dRenamer(t58Hist);
                List<RenameItem> t58Scanned = t58Renamer.Scan(new string[] { t58Dir }, ".NEV", ".R3D", true);
                Assert(t58Scanned.Count == 1, "NevR3dRenamer must preserve paths containing semicolons");

                string t58EvilSrc = Path.Combine(t58Dir, "secret.txt");
                string t58EvilDst = Path.Combine(t58Dir, "CLIP_01.NEV");
                File.WriteAllText(t58Hist, "[{\"timestamp\":\"2026-12-10\",\"operations\":[{\"src\":\""
                    + t58EvilSrc.Replace("\\", "\\\\") + "\",\"dst\":\"" + t58EvilDst.Replace("\\", "\\\\")
                    + "\",\"original_src_name\":\"secret.txt\",\"original_dst_name\":\"CLIP_01.NEV\"}]}]");
                int t58UFail; string t58UMsg;
                int t58UOk = t58Renamer.UndoLastBatch(out t58UFail, out t58UMsg);
                Assert(t58UOk == 0 && t58UFail == 1 && File.Exists(t58EvilDst) && !File.Exists(t58EvilSrc),
                    "Tampered Undo operation outside {.nev, .r3d} or mismatched stem must be rejected");

                // ---------------------------------------------------------
                // 59. Legacy NXIngest -> Pudding Migration, UNC Override Rejection & Paired WAV Verify
                // ---------------------------------------------------------
                Console.WriteLine("[59] Testing Legacy Migration, UNC Override Guard & Paired WAV Target Verify...");
                string t59OldDir = Path.Combine(testRoot, "t59_NXIngest");
                string t59NewDir = Path.Combine(testRoot, "t59_Pudding");
                Directory.CreateDirectory(t59OldDir);
                File.WriteAllText(Path.Combine(t59OldDir, "settings.json"), "{\"TargetRootDir\":\"D:\\\\Legacy\"}");
                PuddingIngest.Core.SettingsStore.MigrateLegacyDirectoryIfNeeded(t59OldDir, t59NewDir);
                Assert(File.Exists(Path.Combine(t59NewDir, "settings.json")) && File.Exists(Path.Combine(t59OldDir, "settings.json")),
                    "Legacy migration must copy settings non-destructively to Pudding dir");

                string prevOv = Environment.GetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar);
                Environment.SetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar, @"\\evil-server\share");
                try
                {
                    string resolvedSetDir = PuddingIngest.Core.SettingsStore.GetSettingsDirectory();
                    Assert(!resolvedSetDir.StartsWith("\\\\", StringComparison.Ordinal),
                        "UNC PUDDING_SETTINGS_APPDATA override must be rejected");
                }
                finally
                {
                    Environment.SetEnvironmentVariable(PuddingIngest.Core.SettingsStore.SettingsAppDataEnvVar, prevOv);
                }

                string t59Src = Path.Combine(testRoot, "t59_src");
                string t59Dst = Path.Combine(testRoot, "t59_dst");
                Directory.CreateDirectory(t59Src);
                Directory.CreateDirectory(Path.Combine(t59Dst, "NEF"));
                string t59Nef = Path.Combine(t59Src, "DSC_5901.NEF");
                string t59Wav = Path.Combine(t59Src, "DSC_5901.WAV");
                File.WriteAllBytes(t59Nef, new byte[] { 1, 2, 3, 4 });
                File.WriteAllBytes(t59Wav, new byte[] { 5, 6, 7 });
                File.WriteAllBytes(Path.Combine(t59Dst, "NEF", "DSC_5901.NEF"), new byte[] { 1, 2, 3, 4 });
                TargetVerifySummary t59Verify = TargetDirectoryVerifier.Verify(
                    new List<MediaItem> { new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", FileName = "DSC_5901.NEF", SourcePath = t59Nef, SizeBytes = 4, PairedVoicePath = t59Wav } },
                    t59Dst, new IngestRules(), TargetVerifyMode.DeepSha256, CancellationToken.None, null);
                Assert(t59Verify.ConflictCount == 1 && t59Verify.MatchedCount == 0,
                    "Missing paired WAV on target must be flagged as Conflict rather than Matched");

                // ---------------------------------------------------------
                // 60. Corrupt JSON .bak Recovery (Settings, History, Renamer)
                // ---------------------------------------------------------
                Console.WriteLine("[60] Testing Corrupt JSON .bak Recovery across Settings, History & Renamer...");
                string t60Dir = Path.Combine(testRoot, "t60_recovery");
                Directory.CreateDirectory(t60Dir);

                // 60a) SettingsStore: two valid saves -> .bak exists -> corrupt primary -> LoadFromFile recovers from .bak
                string t60SetPath = Path.Combine(t60Dir, "settings.json");
                IngestSettings t60S1 = IngestSettings.CreateDefault();
                t60S1.TargetRootDir = @"D:\GoodBackupRoot";
                PuddingIngest.Core.SettingsStore.SaveToFile(t60S1, t60SetPath);
                IngestSettings t60S2 = IngestSettings.CreateDefault();
                t60S2.TargetRootDir = @"D:\LatestGoodRoot";
                PuddingIngest.Core.SettingsStore.SaveToFile(t60S2, t60SetPath);
                Assert(File.Exists(t60SetPath + ".bak"), "Second SaveToFile must create .bak backup");
                File.WriteAllText(t60SetPath, "{ CORRUPT_JSON_TRUNCATED");
                IngestSettings t60Recovered = PuddingIngest.Core.SettingsStore.LoadFromFile(t60SetPath);
                Assert(t60Recovered != null && t60Recovered.TargetRootDir == @"D:\GoodBackupRoot",
                    "Corrupt settings.json must fall back to valid .bak backup instead of resetting to defaults");
                Assert(Directory.GetFiles(t60Dir, "settings.json.corrupt.*").Length >= 1,
                    "Corrupt settings.json must be quarantined before fallback");

                // 60b) IngestHistoryStore: corrupt primary recovers from .bak on next append without wiping history
                string t60HistPath = Path.Combine(t60Dir, "ingest_history.json");
                List<MediaItem> t60Items1 = new List<MediaItem> { new MediaItem { Category = MediaCategories.NEF, FileName = "H1.NEF", SizeBytes = 100, ModifiedUnixSeconds = 1795500001 } };
                List<MediaItem> t60Items2 = new List<MediaItem> { new MediaItem { Category = MediaCategories.NEF, FileName = "H2.NEF", SizeBytes = 200, ModifiedUnixSeconds = 1795500002 } };
                List<MediaItem> t60Items3 = new List<MediaItem> { new MediaItem { Category = MediaCategories.NEF, FileName = "H3.NEF", SizeBytes = 300, ModifiedUnixSeconds = 1795500003 } };
                IngestHistoryStore.RecordBatchArchiveToFile(t60HistPath, t60Items1, @"D:\Hist1", "", "copy");
                IngestHistoryStore.RecordBatchArchiveToFile(t60HistPath, t60Items2, @"D:\Hist2", "", "copy");
                File.WriteAllText(t60HistPath, "{ BROKEN_HISTORY");
                IngestHistoryStore.RecordBatchArchiveToFile(t60HistPath, t60Items3, @"D:\Hist3", "", "copy");
                List<CardArchiveRecord> t60Recs = IngestHistoryStore.LoadAllRecordsFromFile(t60HistPath);
                Assert(t60Recs.Count == 2 && t60Recs.Any(r => r.TargetProjectDir == @"D:\Hist1") && t60Recs.Any(r => r.TargetProjectDir == @"D:\Hist3"),
                    "Corrupt ingest_history.json must recover prior record from .bak before appending new record, got count=" + t60Recs.Count);

                // 60c) NevR3dRenamer: corrupt rename_history.json recovers from .bak
                string t60RenHist = Path.Combine(t60Dir, "rename_history.json");
                string t60RenWork = Path.Combine(t60Dir, "ren_work");
                Directory.CreateDirectory(t60RenWork);
                File.WriteAllBytes(Path.Combine(t60RenWork, "A01.NEV"), new byte[] { 1, 2 });
                File.WriteAllBytes(Path.Combine(t60RenWork, "A02.NEV"), new byte[] { 3, 4 });
                NevR3dRenamer t60Ren = new NevR3dRenamer(t60RenHist);
                int t60ROk, t60RSkip, t60RFail;
                t60Ren.ExecuteRename(t60Ren.Scan(new string[] { Path.Combine(t60RenWork, "A01.NEV") }, ".NEV", ".R3D", false), false, out t60ROk, out t60RSkip, out t60RFail);
                t60Ren.ExecuteRename(t60Ren.Scan(new string[] { Path.Combine(t60RenWork, "A02.NEV") }, ".NEV", ".R3D", false), false, out t60ROk, out t60RSkip, out t60RFail);
                File.WriteAllText(t60RenHist, "[BROKEN_RENAME_JSON");
                Assert(t60Ren.HasUndoHistory(), "Corrupt rename_history.json must recover undo history from .bak");

                // ---------------------------------------------------------
                // 61. Strict HideOtherCategoryCard Semantics & Essential Other Classification
                // ---------------------------------------------------------
                Console.WriteLine("[61] Testing Strict HideOtherCategoryCard Semantics & Essential Other Classification...");
                MediaItem t61Sidecar = new MediaItem { Category = MediaCategories.Other, Subcategory = "Sidecar", FileName = "CLIP.XMP", CameraModel = "NIKON Z 8", ShootTime = new DateTime(2026, 11, 20), IsSelected = true };
                MediaItem t61Audio = new MediaItem { Category = MediaCategories.Other, Subcategory = "Audio", FileName = "ZOOM001.WAV", CameraModel = "ZOOM F3", ShootTime = new DateTime(2026, 11, 21), IsSelected = true };
                MediaItem t61Video = new MediaItem { Category = MediaCategories.Other, Subcategory = "Video", FileName = "CLIP.MP4", CameraModel = "SONY FX3", ShootTime = new DateTime(2026, 11, 22), IsSelected = true };
                MediaItem t61Junk = new MediaItem { Category = MediaCategories.Other, Subcategory = "Other", FileName = "README.TXT", CameraModel = "JUNK_CAM", ShootTime = new DateTime(2026, 11, 23), IsSelected = true };
                MediaItem t61Nef = new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", FileName = "DSC_6100.NEF", CameraModel = "NIKON Z 8", ShootTime = new DateTime(2026, 11, 19), IsSelected = true };
                Assert(MediaScanner.IsEssentialOtherMedia(t61Sidecar) && MediaScanner.IsEssentialOtherMedia(t61Audio) && MediaScanner.IsEssentialOtherMedia(t61Video) && !MediaScanner.IsEssentialOtherMedia(t61Junk),
                    "IsEssentialOtherMedia must still distinguish Video/Audio/Sidecar from plain junk for empty-state & eject warnings");
                Assert(MediaScanner.IsHiddenOtherMedia(t61Sidecar, true)
                    && MediaScanner.IsHiddenOtherMedia(t61Audio, true)
                    && MediaScanner.IsHiddenOtherMedia(t61Video, true)
                    && MediaScanner.IsHiddenOtherMedia(t61Junk, true)
                    && !MediaScanner.IsHiddenOtherMedia(t61Nef, true),
                    "When HideOtherCategoryCard is enabled, ALL MediaCategories.Other items (including Sidecar/Audio/Video) must be hidden while primary media stays visible");
                Assert(!MediaScanner.IsHiddenOtherMedia(t61Sidecar, false)
                    && !MediaScanner.IsHiddenOtherMedia(t61Junk, false),
                    "When HideOtherCategoryCard is disabled, no Other items may be hidden");
                List<MediaItem> t61All = new List<MediaItem> { t61Sidecar, t61Audio, t61Video, t61Junk };
                int t61Unk;
                List<CameraModelSummary> t61CamsHidden = MediaScanner.CollectCameraModelSummaries(t61All, true, out t61Unk);
                List<CameraModelSummary> t61CamsShown = MediaScanner.CollectCameraModelSummaries(t61All, false, out t61Unk);
                Assert(t61CamsHidden.Count == 0 && t61CamsShown.Count == 4,
                    "CollectCameraModelSummaries must strictly exclude all Other items when hideOther=true and include them when hideOther=false");
                List<DateTime> t61DatesHidden = MediaScanner.CollectDistinctShootDates(t61All, true, true);
                List<DateTime> t61DatesShown = MediaScanner.CollectDistinctShootDates(t61All, true, false);
                Assert(t61DatesHidden.Count == 0 && t61DatesShown.Count == 4,
                    "CollectDistinctShootDates must strictly exclude all Other items when hideOther=true and include them when hideOther=false");

                // ---------------------------------------------------------
                // 62. Paired WAV Safe-Cut Atomicity, Delete Error Accounting & Manifest Order
                // ---------------------------------------------------------
                Console.WriteLine("[62] Testing Paired WAV Safe-Cut Atomicity, Delete Failure Reporting & Manifest Order...");
                // 62a) Main file locked against delete (FileShare.Read allows copy+verify, blocks Delete) -> paired WAV must NOT be deleted!
                string t62aSrc = Path.Combine(testRoot, "t62a_src");
                string t62aDst = Path.Combine(testRoot, "t62a_dst");
                Directory.CreateDirectory(t62aSrc);
                string t62aNef = Path.Combine(t62aSrc, "DSC_6201.NEF");
                string t62aWav = Path.Combine(t62aSrc, "DSC_6201.WAV");
                File.WriteAllBytes(t62aNef, Encoding.ASCII.GetBytes("MAIN_NEF_PAYLOAD_62A"));
                File.WriteAllBytes(t62aWav, Encoding.ASCII.GetBytes("PAIRED_WAV_PAYLOAD_62A"));
                MediaItem t62aItem = new MediaItem
                {
                    SourcePath = t62aNef,
                    FileName = "DSC_6201.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "Standard",
                    SizeBytes = new FileInfo(t62aNef).Length,
                    PairedVoicePath = t62aWav,
                    PairedVoiceSizeBytes = new FileInfo(t62aWav).Length,
                    IsSelected = true
                };
                CopyExecutionResult t62aRes;
                using (FileStream holdMain = new FileStream(t62aNef, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    t62aRes = copier.Execute(new List<MediaItem> { t62aItem }, t62aDst, "cut", new IngestRules(), CancellationToken.None, null, null);
                }
                Assert(File.Exists(t62aNef) && File.Exists(t62aWav),
                    "When main source delete fails in Safe-Cut, paired WAV must remain intact on source card (no tearing)");
                Assert(t62aRes.ErrorCount == 1 && t62aItem.HasCopyError && t62aRes.Entries.Count == 2,
                    "Main source delete failure must report ErrorCount=1 and preserve both manifest entries");
                Assert(t62aRes.Entries[0].RelPath.EndsWith("DSC_6201.NEF", StringComparison.OrdinalIgnoreCase)
                    && t62aRes.Entries[1].RelPath.EndsWith("DSC_6201.WAV", StringComparison.OrdinalIgnoreCase)
                    && t62aRes.Entries[1].Status == "WAV_COPIED",
                    "Single-thread manifest must emit main entry before WAV entry and downgrade WAV status to WAV_COPIED when main delete failed");

                // 62b) Paired WAV locked against delete -> must increment ErrorCount, add FailedItems, and mark WAV_SOURCE_DELETE_FAILED
                string t62bSrc = Path.Combine(testRoot, "t62b_src");
                string t62bDst = Path.Combine(testRoot, "t62b_dst");
                Directory.CreateDirectory(t62bSrc);
                string t62bNef = Path.Combine(t62bSrc, "DSC_6202.NEF");
                string t62bWav = Path.Combine(t62bSrc, "DSC_6202.WAV");
                File.WriteAllBytes(t62bNef, Encoding.ASCII.GetBytes("MAIN_NEF_PAYLOAD_62B"));
                File.WriteAllBytes(t62bWav, Encoding.ASCII.GetBytes("PAIRED_WAV_PAYLOAD_62B"));
                MediaItem t62bItem = new MediaItem
                {
                    SourcePath = t62bNef,
                    FileName = "DSC_6202.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "Standard",
                    SizeBytes = new FileInfo(t62bNef).Length,
                    PairedVoicePath = t62bWav,
                    PairedVoiceSizeBytes = new FileInfo(t62bWav).Length,
                    IsSelected = true
                };
                CopyExecutionResult t62bRes;
                using (FileStream holdWav = new FileStream(t62bWav, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    t62bRes = copier.Execute(new List<MediaItem> { t62bItem }, t62bDst, "cut", new IngestRules(), CancellationToken.None, null, null);
                }
                Assert(!File.Exists(t62bNef) && File.Exists(t62bWav),
                    "Unlocked main source moves while locked WAV remains on card");
                Assert(t62bRes.ErrorCount == 1 && t62bItem.HasCopyError && t62bRes.FailedItems.Count == 1
                    && t62bRes.Entries.Count == 2 && t62bRes.Entries[1].Status == "WAV_SOURCE_DELETE_FAILED",
                    "Failed paired WAV delete must increment ErrorCount, mark HasCopyError/FailedItems, and log WAV_SOURCE_DELETE_FAILED");

                // ---------------------------------------------------------
                // 63. ReadOnly Orphaned .nxpart Cleanup & Same-Letter Card Swap Detection
                // ---------------------------------------------------------
                Console.WriteLine("[63] Testing ReadOnly Orphaned .nxpart Cleanup & Same-Drive-Letter Card Swap Detection...");
                string t63Src = Path.Combine(testRoot, "t63_src");
                string t63Dst = Path.Combine(testRoot, "t63_dst");
                Directory.CreateDirectory(t63Src);
                Directory.CreateDirectory(Path.Combine(t63Dst, "NEF"));
                string t63Orphan = Path.Combine(t63Dst, "NEF", "OLD_CRASH.NEF" + SafeCopier.TempPartSuffix);
                File.WriteAllBytes(t63Orphan, new byte[] { 9, 9, 9 });
                File.SetAttributes(t63Orphan, FileAttributes.ReadOnly);
                string t63Good = Path.Combine(t63Src, "DSC_6301.NEF");
                File.WriteAllBytes(t63Good, Encoding.ASCII.GetBytes("GOOD_NEF_63"));
                MediaItem t63Item = new MediaItem
                {
                    SourcePath = t63Good,
                    FileName = "DSC_6301.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "Standard",
                    SizeBytes = new FileInfo(t63Good).Length,
                    IsSelected = true
                };
                CopyExecutionResult t63Res = copier.Execute(new List<MediaItem> { t63Item }, t63Dst, "copy", new IngestRules(), CancellationToken.None, null, null);
                Assert(t63Res.Succeeded && !File.Exists(t63Orphan),
                    "CleanupOrphanedPartFiles must cleanly remove ReadOnly orphaned .nxpart files");

                List<DriveSourceInfo> t63PrevDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"E:\", VolumeName = "CARD_A", IsRemovable = true, IsEjectable = true, HasNikonMedia = true, VolumeSerialNumber = 0x11112222u }
                };
                List<DriveSourceInfo> t63SameDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"E:\", VolumeName = "CARD_A", IsRemovable = true, IsEjectable = true, HasNikonMedia = true, VolumeSerialNumber = 0x11112222u }
                };
                List<DriveSourceInfo> t63SwappedDrives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"E:\", VolumeName = "CARD_B", IsRemovable = true, IsEjectable = true, HasNikonMedia = true, VolumeSerialNumber = 0x99998888u }
                };
                Assert(DriveService.DetectNewlyInsertedRemovableDrives(t63PrevDrives, t63SameDrives).Count == 0,
                    "Unchanged serial on same drive letter must not trigger false hot-plug");
                List<DriveSourceInfo> t63DetectedSwap = DriveService.DetectNewlyInsertedRemovableDrives(t63PrevDrives, t63SwappedDrives);
                Assert(t63DetectedSwap.Count == 1 && t63DetectedSwap[0].VolumeSerialNumber == 0x99998888u,
                    "Fast card swap reusing same drive letter with different VolumeSerialNumber must trigger hot-plug detection");

                // ---------------------------------------------------------
                // 64. AtomicFileStore Concurrent Read/Write Stress & Zero Leftover .tmp
                // ---------------------------------------------------------
                Console.WriteLine("[64] Testing AtomicFileStore Concurrent Read/Write Stress & Zero Leftover .tmp...");
                string t64Dir = Path.Combine(testRoot, "t64_stress");
                Directory.CreateDirectory(t64Dir);
                string t64File = Path.Combine(t64Dir, "concurrent.json");
                AtomicFileStore.WriteBytesAtomic(t64File, Encoding.UTF8.GetBytes("{\"v\":0}"));
                int t64Errors = 0;
                System.Threading.Tasks.Task[] t64Tasks = new System.Threading.Tasks.Task[6];
                for (int ti = 0; ti < t64Tasks.Length; ti++)
                {
                    int workerId = ti;
                    t64Tasks[ti] = System.Threading.Tasks.Task.Run(delegate
                    {
                        for (int iter = 0; iter < 15; iter++)
                        {
                            string payload = "{\"v\":" + (workerId * 100 + iter) + "}";
                            if (!AtomicFileStore.WriteBytesAtomic(t64File, Encoding.UTF8.GetBytes(payload)))
                                Interlocked.Increment(ref t64Errors);
                            bool ioErr;
                            string parsed = AtomicFileStore.ReadAndParseSafe<string>(t64File, delegate(byte[] b)
                            {
                                string s = Encoding.UTF8.GetString(b);
                                return (s.StartsWith("{\"v\":") && s.EndsWith("}")) ? s : null;
                            }, out ioErr);
                            if (ioErr || string.IsNullOrEmpty(parsed))
                                Interlocked.Increment(ref t64Errors);
                        }
                    });
                }
                System.Threading.Tasks.Task.WaitAll(t64Tasks);
                Assert(t64Errors == 0 && Directory.GetFiles(t64Dir, "*.tmp").Length == 0,
                    "AtomicFileStore must handle concurrent writes/reads cleanly with zero errors and zero leftover .tmp files (errs=" + t64Errors + ")");

                // ---------------------------------------------------------
                // 65. Zero-Copy NativeCngSha256 & Overlapped Direct Read Equivalence + Pool Reuse
                // ---------------------------------------------------------
                Console.WriteLine("[65] Testing Zero-Copy NativeCngSha256, Overlapped Direct Read Equivalence & Native Pool Reuse...");
                Assert(NativeCngSha256.IsAvailable, "Windows CNG bcrypt.dll SHA256 provider must be available on Windows 10/11");
                string t65Dir = Path.Combine(testRoot, "t65_zerocopy");
                Directory.CreateDirectory(t65Dir);
                int[] t65Sizes = new int[] { 0, 1, 4095, 4096, 4097, 1024 * 1024 + 13, 9 * 1024 * 1024 + 519 };
                using (AlignedNativeBufferPool t65Pool = new AlignedNativeBufferPool(AlignedNativeBufferPool.DefaultBufferSize, 4))
                {
                    for (int si = 0; si < t65Sizes.Length; si++)
                    {
                        string fpath = Path.Combine(t65Dir, "ZC_" + si + ".BIN");
                        byte[] payload = new byte[t65Sizes[si]];
                        for (int k = 0; k < payload.Length; k += 257) payload[k] = (byte)((k * 7 + si * 19) & 0xFF);
                        File.WriteAllBytes(fpath, payload);

                        string expectedHex;
                        using (System.Security.Cryptography.SHA256Managed refSha = new System.Security.Cryptography.SHA256Managed())
                        {
                            expectedHex = NativeCngSha256.BytesToHex(refSha.ComputeHash(payload));
                        }
                        string directHex;
                        bool usedDirect = FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(fpath, CancellationToken.None, null, t65Pool, out directHex);
                        Assert(usedDirect && string.Equals(expectedHex, directHex, StringComparison.OrdinalIgnoreCase),
                            "Zero-copy overlapped direct SHA-256 mismatch for size " + t65Sizes[si]);
                    }
                    Assert(t65Pool.TotalAllocated >= 1 && t65Pool.TotalAllocated <= 3 && t65Pool.ReuseCount >= 5,
                        string.Format("AlignedNativeBufferPool must reuse <=3 depth-2 buffers across files (alloc={0}, reuse={1})",
                            t65Pool.TotalAllocated, t65Pool.ReuseCount));
                }

                // ---------------------------------------------------------
                // ---------------------------------------------------------
                // 66. 2-Mode WriteVerifyMode Migration, WriteThrough/NAS Policy, Dynamic Backpressure & 1-Worker SSD Scheduler
                // ---------------------------------------------------------
                Console.WriteLine("[66] Testing 2-Mode WriteVerifyMode Migration, NAS Fallback, Backpressure & SSD Scheduler Matrix...");
                Assert(IngestSettings.NormalizeWriteVerifyMode("strict_writethrough") == "strict"
                    && IngestSettings.NormalizeWriteVerifyMode("writethrough") == "strict"
                    && IngestSettings.NormalizeWriteVerifyMode("strict") == "strict"
                    && IngestSettings.NormalizeWriteVerifyMode("buffered") == "buffered"
                    && IngestSettings.NormalizeWriteVerifyMode("fast") == "buffered"
                    && IngestSettings.NormalizeWriteVerifyMode("") == "strict",
                    "NormalizeWriteVerifyMode must smoothly migrate legacy 3-way values into 2 modes (strict / buffered)");

                string t66SetFile = Path.Combine(testRoot, "t66_wt_settings.json");
                IngestSettings t66Set = IngestSettings.CreateDefault();
                t66Set.WriteVerifyMode = "strict_writethrough";
                PuddingIngest.Core.SettingsStore.SaveToFile(t66Set, t66SetFile);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(t66SetFile).WriteVerifyMode == "strict",
                    "Legacy strict_writethrough in persisted JSON must migrate cleanly to strict");
                t66Set.WriteVerifyMode = "buffered";
                PuddingIngest.Core.SettingsStore.SaveToFile(t66Set, t66SetFile);
                Assert(PuddingIngest.Core.SettingsStore.LoadFromFile(t66SetFile).WriteVerifyMode == "buffered",
                    "Fast (buffered) mode must persist cleanly across JSON roundtrip");

                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, 10, 8) == 1,
                    "strict on SSD must use exactly 1 lightweight decoupled verify worker (avoiding 2-worker single-SSD contention)");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Ssd, true, StorageMediaKind.Ssd, 10, 8) == 1,
                    "Dual SSD targets in strict mode must use 1 decoupled verify worker");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("buffered", StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, 10, 8) == 1,
                    "fast (buffered) on SSD with >=2 items must use 1 decoupled Flush(true)+commit worker");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, 1, 8) == 0,
                    "Single-item batch must keep 0 decoupled workers");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Hdd, false, StorageMediaKind.Unknown, 10, 8) == 0,
                    "HDD primary target must strictly disable decoupled read/write overlap");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("buffered", StorageMediaKind.Hdd, false, StorageMediaKind.Unknown, 10, 8) == 0,
                    "HDD target in fast mode must use sequential batch flush instead of decoupled overlap");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Ssd, true, StorageMediaKind.Hdd, 10, 8) == 0,
                    "Secondary HDD target must disable decoupled overlap to avoid HDD seek thrashing");
                Assert(SafeCopier.DecideDecoupledVerifyWorkers("strict", StorageMediaKind.Network, false, StorageMediaKind.Unknown, 10, 8) == 0,
                    "Network/NAS target must disable decoupled overlap");

                Assert(SafeCopier.DecideUseChunkWriteThrough("strict", StorageMediaKind.Ssd)
                    && SafeCopier.DecideUseChunkWriteThrough("strict", StorageMediaKind.Hdd)
                    && SafeCopier.DecideUseChunkWriteThrough("strict", StorageMediaKind.Unknown)
                    && !SafeCopier.DecideUseChunkWriteThrough("strict", StorageMediaKind.Network)
                    && !SafeCopier.DecideUseChunkWriteThrough("buffered", StorageMediaKind.Ssd)
                    && !SafeCopier.DecideUseChunkWriteThrough("buffered", StorageMediaKind.Hdd),
                    "DecideUseChunkWriteThrough must enable WriteThrough for local strict targets, disable for NAS/Network fallback, and disable for fast mode");

                int bpJobsBig; long bpBytesBig;
                SafeCopier.DecideDecoupledBackpressureLimits(200L * 1024L * 1024L * 1024L, out bpJobsBig, out bpBytesBig);
                Assert(bpJobsBig == 2 && bpBytesBig >= 19L * 1024L * 1024L * 1024L,
                    "Plentiful SSD free space (>50 GB) must allow 19 GB .NEV clips without stalling while capping maxQueuedJobs==2");
                int bpJobsMid; long bpBytesMid;
                SafeCopier.DecideDecoupledBackpressureLimits(30L * 1024L * 1024L * 1024L, out bpJobsMid, out bpBytesMid);
                Assert(bpJobsMid == 2 && bpBytesMid == (30L * 1024L * 1024L * 1024L) / 4,
                    "Mid free space (15-50 GB) must scale backpressure proportionally");
                int bpJobsTight; long bpBytesTight;
                SafeCopier.DecideDecoupledBackpressureLimits(10L * 1024L * 1024L * 1024L, out bpJobsTight, out bpBytesTight);
                int bpJobsUnk; long bpBytesUnk;
                SafeCopier.DecideDecoupledBackpressureLimits(-1, out bpJobsUnk, out bpBytesUnk);
                Assert(bpJobsTight == 2 && bpBytesTight == 2L * 1024L * 1024L * 1024L
                    && bpJobsUnk == 2 && bpBytesUnk == 2L * 1024L * 1024L * 1024L,
                    "Tight (<=15 GB) or unknown free space must tighten backpressure cap to 2 GB");

                string t66Src = Path.Combine(testRoot, "t66_wt_src");
                string t66Dst = Path.Combine(testRoot, "t66_wt_dst");
                Directory.CreateDirectory(t66Src);
                File.WriteAllBytes(Path.Combine(t66Src, "WT1.NEF"), Encoding.ASCII.GetBytes("WRITETHROUGH_PAYLOAD_1"));
                File.WriteAllBytes(Path.Combine(t66Src, "WT2.NEF"), Encoding.ASCII.GetBytes("WRITETHROUGH_PAYLOAD_2"));
                List<MediaItem> t66Items = MediaScanner.Scan(t66Src, new IngestRules(), CancellationToken.None).Items;
                SafeCopier t66SsdCopier = new SafeCopier();
                t66SsdCopier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Ssd; };
                CopyExecutionResult t66Res = t66SsdCopier.Execute(t66Items, t66Dst, null, "copy", "strict_writethrough", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t66Res.Succeeded && t66Res.UsedDecoupledPipeline && t66Res.DecoupledVerifyWorkers == 1
                    && t66Res.UsedPrimaryWriteThrough && !t66Res.UsedFastNoReadback && t66Res.SuccessCount == 2
                    && File.Exists(t66Res.MhlReportPath)
                    && !string.IsNullOrEmpty(t66Res.ReportPath) && File.ReadAllText(t66Res.ReportPath, Encoding.UTF8).Contains("Write-Through"),
                    "Legacy strict_writethrough on SSD must map to strict 1-worker decoupled WriteThrough + physical verify + MHL");

                // ---------------------------------------------------------
                // 67. Decoupled SSD Pipeline: Order Preservation, Same-Name Isolation, Paired WAV Safe-Cut & Dual-Disk
                // ---------------------------------------------------------
                Console.WriteLine("[67] Testing Decoupled SSD Pipeline (Manifest Order, Same-Name Isolation, Paired WAV Safe-Cut & Dual-Disk)...");
                string t67SrcA = Path.Combine(testRoot, "t67_src", "100NCZ_8");
                string t67SrcB = Path.Combine(testRoot, "t67_src", "101NCZ_8");
                string t67DstPri = Path.Combine(testRoot, "t67_dst_pri");
                string t67DstSec = Path.Combine(testRoot, "t67_dst_sec");
                Directory.CreateDirectory(t67SrcA);
                Directory.CreateDirectory(t67SrcB);
                byte[] t67Big = new byte[5 * 1024 * 1024 + 123];
                for (int bi = 0; bi < t67Big.Length; bi += 1021) t67Big[bi] = (byte)(bi & 0xFF);
                string t67F0 = Path.Combine(t67SrcA, "DSC_6701.NEF");
                string t67F0Wav = Path.Combine(t67SrcA, "DSC_6701.WAV");
                string t67F1 = Path.Combine(t67SrcB, "DSC_6701.NEF"); // Same filename from 2nd folder -> must auto-rename _1 without .nxpart collision!
                string t67F2 = Path.Combine(t67SrcA, "DSC_6702.NEF");
                string t67F3 = Path.Combine(t67SrcA, "DSC_6703.NEF");
                string t67F4 = Path.Combine(t67SrcA, "DSC_6704.NEF");
                File.WriteAllBytes(t67F0, Encoding.ASCII.GetBytes("T67_FOLDER_A_DSC6701"));
                File.WriteAllBytes(t67F0Wav, Encoding.ASCII.GetBytes("T67_PAIRED_WAV"));
                File.WriteAllBytes(t67F1, Encoding.ASCII.GetBytes("T67_FOLDER_B_DIFFERENT_DSC6701"));
                File.WriteAllBytes(t67F2, t67Big);
                File.WriteAllBytes(t67F3, Encoding.ASCII.GetBytes("T67_SMALL_3"));
                File.WriteAllBytes(t67F4, Encoding.ASCII.GetBytes("T67_SMALL_4"));
                List<MediaItem> t67Items = new List<MediaItem>
                {
                    new MediaItem { SourcePath = t67F0, FileName = "DSC_6701.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t67F0).Length, PairedVoicePath = t67F0Wav, PairedVoiceSizeBytes = new FileInfo(t67F0Wav).Length, IsSelected = true },
                    new MediaItem { SourcePath = t67F1, FileName = "DSC_6701.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t67F1).Length, IsSelected = true },
                    new MediaItem { SourcePath = t67F2, FileName = "DSC_6702.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t67F2).Length, IsSelected = true },
                    new MediaItem { SourcePath = t67F3, FileName = "DSC_6703.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t67F3).Length, IsSelected = true },
                    new MediaItem { SourcePath = t67F4, FileName = "DSC_6704.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t67F4).Length, IsSelected = true }
                };
                CopyExecutionResult t67Res = copier.Execute(t67Items, t67DstPri, t67DstSec, "cut", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t67Res.Succeeded && t67Res.SuccessCount == 5 && t67Res.ErrorCount == 0 && t67Res.SecondaryErrorCount == 0,
                    "Decoupled dual-disk safe-cut batch must succeed cleanly");
                Assert(t67Res.Entries.Count == 6
                    && t67Res.Entries[0].RelPath.EndsWith("DSC_6701.NEF", StringComparison.OrdinalIgnoreCase)
                    && t67Res.Entries[1].RelPath.EndsWith("DSC_6701.WAV", StringComparison.OrdinalIgnoreCase)
                    && t67Res.Entries[2].RelPath.EndsWith("DSC_6701_1.NEF", StringComparison.OrdinalIgnoreCase)
                    && t67Res.Entries[3].RelPath.EndsWith("DSC_6702.NEF", StringComparison.OrdinalIgnoreCase)
                    && t67Res.Entries[4].RelPath.EndsWith("DSC_6703.NEF", StringComparison.OrdinalIgnoreCase)
                    && t67Res.Entries[5].RelPath.EndsWith("DSC_6704.NEF", StringComparison.OrdinalIgnoreCase),
                    "Decoupled pipeline must strictly preserve original manifest ordering and prevent same-name .nxpart collisions");
                Assert(!File.Exists(t67F0) && !File.Exists(t67F0Wav) && !File.Exists(t67F1) && !File.Exists(t67F2),
                    "Safe-cut in decoupled pipeline must delete all verified main & paired WAV source files");
                Assert(File.Exists(Path.Combine(t67DstPri, "NEF", "DSC_6701_1.NEF"))
                    && File.Exists(Path.Combine(t67DstSec, "NEF", "DSC_6701_1.NEF"))
                    && Directory.GetFiles(t67DstPri, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                    "Both primary and secondary targets must contain auto-renamed files with zero leftover .nxpart files");

                // ---------------------------------------------------------
                // 68. Buffered Double-Buffered SHA-256 & Multi-Worker Deep TargetDirectoryVerifier
                // ---------------------------------------------------------
                Console.WriteLine("[68] Testing Buffered Double-Buffered SHA-256 & Multi-Worker Deep TargetDirectoryVerifier...");
                string t68Src = Path.Combine(testRoot, "t68_src");
                string t68Dst = Path.Combine(testRoot, "t68_dst");
                Directory.CreateDirectory(t68Src);
                Directory.CreateDirectory(Path.Combine(t68Dst, "NEF"));
                List<MediaItem> t68Items = new List<MediaItem>();
                for (int idx = 0; idx < 6; idx++)
                {
                    string fn = string.Format("V68_{0:D2}.NEF", idx);
                    string sp = Path.Combine(t68Src, fn);
                    byte[] data = (idx == 0) ? new byte[5 * 1024 * 1024 + 37] : Encoding.ASCII.GetBytes("VERIFY_ITEM_" + idx);
                    if (idx == 0) { for (int k = 0; k < data.Length; k += 509) data[k] = (byte)(k & 0xFF); }
                    File.WriteAllBytes(sp, data);
                    if (idx < 4)
                    {
                        File.WriteAllBytes(Path.Combine(t68Dst, "NEF", fn), data);
                    }
                    else if (idx == 4)
                    {
                        // Same size conflict
                        byte[] bad = (byte[])data.Clone();
                        bad[0] ^= 0xFF;
                        File.WriteAllBytes(Path.Combine(t68Dst, "NEF", fn), bad);
                    }
                    t68Items.Add(new MediaItem { SourcePath = sp, FileName = fn, Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = data.Length, IsSelected = true });
                }
                // Verify buffered double-buffered path (>4MB) matches SHA256Managed
                string t68BufHash = FastSha256Engine.ComputeSha256Buffered(t68Items[0].SourcePath, CancellationToken.None, null, null);
                string t68RefHash;
                using (System.Security.Cryptography.SHA256Managed refSha68 = new System.Security.Cryptography.SHA256Managed())
                {
                    t68RefHash = NativeCngSha256.BytesToHex(refSha68.ComputeHash(File.ReadAllBytes(t68Items[0].SourcePath)));
                }
                Assert(string.Equals(t68BufHash, t68RefHash, StringComparison.OrdinalIgnoreCase),
                    "Double-buffered ComputeSha256Buffered (>4MB) must match SHA256Managed bit-for-bit");

                TargetVerifySummary t68Sum = TargetDirectoryVerifier.Verify(t68Items, t68Dst, new IngestRules(), TargetVerifyMode.DeepSha256, CancellationToken.None, null);
                Assert(!t68Sum.WasCancelled && t68Sum.MatchedCount == 4 && t68Sum.ConflictCount == 1 && t68Sum.MissingCount == 1
                    && t68Sum.Items.Count == 6
                    && t68Sum.Items[0].Item.FileName == "V68_00.NEF" && t68Sum.Items[0].State == TargetVerifyState.Matched
                    && t68Sum.Items[4].Item.FileName == "V68_04.NEF" && t68Sum.Items[4].State == TargetVerifyState.Conflict
                    && t68Sum.Items[5].Item.FileName == "V68_05.NEF" && t68Sum.Items[5].State == TargetVerifyState.Missing,
                    "Parallel deep TargetDirectoryVerifier must accurately classify matched/conflict/missing and preserve item order");

                // ---------------------------------------------------------
                // 69. Overlapped Direct Read Mid-Stream Cancellation Safety
                // ---------------------------------------------------------
                Console.WriteLine("[69] Testing Overlapped Direct Read Mid-Stream Cancellation & Clean Pool Recovery...");
                string t69File = Path.Combine(testRoot, "t69_cancel.bin");
                byte[] t69Payload = new byte[12 * 1024 * 1024 + 99];
                for (int k = 0; k < t69Payload.Length; k += 4093) t69Payload[k] = (byte)(k & 0xFF);
                File.WriteAllBytes(t69File, t69Payload);
                using (AlignedNativeBufferPool t69Pool = new AlignedNativeBufferPool(AlignedNativeBufferPool.DefaultBufferSize, 4))
                {
                    CancellationTokenSource t69Cts = new CancellationTokenSource();
                    bool threwCancel = false;
                    try
                    {
                        string unusedHex;
                        FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(t69File, t69Cts.Token, delegate(long hashed)
                        {
                            if (hashed > 0) t69Cts.Cancel();
                        }, t69Pool, out unusedHex);
                    }
                    catch (OperationCanceledException)
                    {
                        threwCancel = true;
                    }
                    Assert(threwCancel, "Cancelling during overlapped direct read must throw OperationCanceledException cleanly");
                    // Reuse the exact same pool immediately to verify no buffer corruption or leak occurred
                    string t69AfterHex;
                    bool t69Ok = FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(t69File, CancellationToken.None, null, t69Pool, out t69AfterHex);
                    string t69Expected;
                    using (System.Security.Cryptography.SHA256Managed refSha69 = new System.Security.Cryptography.SHA256Managed())
                    {
                        t69Expected = NativeCngSha256.BytesToHex(refSha69.ComputeHash(t69Payload));
                    }
                    Assert(t69Ok && string.Equals(t69AfterHex, t69Expected, StringComparison.OrdinalIgnoreCase),
                        "Pool buffers must remain completely clean and reusable after mid-stream overlapped cancellation");
                }

                // ---------------------------------------------------------
                // 70. USB/Removable Source Classification, 2 MB Safe Chunking & Verifier Pacing
                // ---------------------------------------------------------
                Console.WriteLine("[70] Testing USB/Removable Classification, 2 MB Safe Chunking & Verifier Pacing...");
                Assert(DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Removable, 0, false),
                    "DriveType.Removable must classify as USB/removable");
                Assert(DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, DriveService.BusTypeUsb, false),
                    "Fixed drive on USB bus (UASP card reader/enclosure) must classify as USB/removable");
                Assert(DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, DriveService.BusTypeSd, false)
                    && DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, DriveService.BusTypeMmc, false)
                    && DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, DriveService.BusType1394, false),
                    "SD/MMC/1394 buses must classify as USB/removable");
                Assert(!DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, DriveService.BusTypeNvme, true),
                    "Native PCIe/Thunderbolt NVMe (BusTypeNvme) must stay on full 8 MB path");
                Assert(!DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Fixed, 11, false)
                    && !DriveService.ClassifyIsUsbOrRemovableStorage(DriveType.Network, 0, false),
                    "Internal SATA/Network drives must NOT classify as USB/removable");

                Assert(SafeCopier.DecideSourceReadChunkBytes(true) == SafeCopier.UsbSafeReadChunkBytes
                    && SafeCopier.UsbSafeReadChunkBytes == 2 * 1024 * 1024
                    && SafeCopier.DecideSourceReadChunkBytes(false) == SafeCopier.DefaultReadChunkBytes
                    && SafeCopier.DefaultReadChunkBytes == 8 * 1024 * 1024,
                    "Source read chunk policy must select 2 MB for USB/removable and 8 MB for local/NVMe");

                Assert(TargetDirectoryVerifier.DecideDeepVerifyWorkers(StorageMediaKind.Ssd, true, 20, 16) == 1
                    && TargetDirectoryVerifier.DecideDeepVerifyWorkers(StorageMediaKind.Ssd, false, 20, 16) == 2
                    && TargetDirectoryVerifier.DecideDeepVerifyWorkers(StorageMediaKind.Hdd, false, 20, 16) == 1,
                    "Deep TargetDirectoryVerifier must stay single-worker for USB/removable sources and 2-worker for local SSD");

                string t70File = Path.Combine(testRoot, "t70_usb_chunk.bin");
                byte[] t70Payload = new byte[5 * 1024 * 1024 + 333];
                for (int k = 0; k < t70Payload.Length; k += 1021) t70Payload[k] = (byte)((k * 7 + 13) & 0xFF);
                File.WriteAllBytes(t70File, t70Payload);
                string t70RefHex;
                using (System.Security.Cryptography.SHA256Managed refSha70 = new System.Security.Cryptography.SHA256Managed())
                {
                    t70RefHex = NativeCngSha256.BytesToHex(refSha70.ComputeHash(t70Payload));
                }
                using (CopyBufferPool t70Pool = new CopyBufferPool(8 * 1024 * 1024, 3))
                {
                    string t70UsbHex = FastSha256Engine.ComputeSha256Buffered(
                        t70File, CancellationToken.None, null, t70Pool, SafeCopier.UsbSafeReadChunkBytes, false);
                    string t70SmallChunkHex = FastSha256Engine.ComputeSha256Buffered(
                        t70File, CancellationToken.None, null, t70Pool, 256 * 1024, true);
                    Assert(string.Equals(t70UsbHex, t70RefHex, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(t70SmallChunkHex, t70RefHex, StringComparison.OrdinalIgnoreCase)
                        && t70Pool.TotalAllocated <= 2,
                        "USB-safe 2 MB single-buffered and capped-chunk SHA-256 must match reference digest and reuse pooled buffers");
                }

                string t70Dst = Path.Combine(testRoot, "t70_usb_dst");
                List<string> t70Logs = new List<string>();
                SafeCopier t70Copier = new SafeCopier();
                t70Copier.DiagnosticUsbSourceDetector = delegate(string p) { return true; };
                MediaItem t70Item = new MediaItem
                {
                    SourcePath = t70File,
                    SourceRoot = testRoot,
                    FileName = "t70_usb_chunk.bin",
                    Category = MediaCategories.NEF,
                    SizeBytes = t70Payload.Length
                };
                CopyExecutionResult t70Res = t70Copier.Execute(
                    new List<MediaItem> { t70Item }, t70Dst, null, "copy", "strict", false, new IngestRules(),
                    CancellationToken.None, null, delegate(string m) { t70Logs.Add(m); });
                Assert(t70Res.Succeeded && t70Res.SuccessCount == 1
                    && t70Res.SourceReadChunkBytesUsed == SafeCopier.UsbSafeReadChunkBytes
                    && t70Logs.Any(l => l.Contains("[USB读卡器保护]")),
                    "SafeCopier on USB source must apply 2 MB chunk pacing, log USB protection notice, and verify cleanly");

                // ---------------------------------------------------------
                // 71. Source Hardware-Error Classification, Transient Retry & Circuit Breaker
                // ---------------------------------------------------------
                Console.WriteLine("[71] Testing Source Hardware-Error Retry Recovery & Circuit Breaker (Decoupled/Offline/Alternating/Multi-Card)...");
                int extractedCode;
                IOException hwErr483 = new IOException("设备硬件出现致命错误，导致请求失败。", unchecked((int)0x800701E3));
                IOException hwErr1117 = new IOException("I/O 设备错误", unchecked((int)0x8007045D));
                IOException hwErr1167 = new IOException("设备未连接", unchecked((int)0x8007048F));
                IOException normalNotFound = new FileNotFoundException("missing", "x.nef");
                IOException diskFullErr = new IOException("磁盘空间不足", unchecked((int)0x80070070));
                Assert(SafeCopier.TryExtractDeviceHardwareWin32Error(hwErr483, out extractedCode) && extractedCode == 483,
                    "Must recognize Win32 ERROR_DEVICE_HARDWARE_ERROR (0x800701E3)");
                Assert(SafeCopier.TryExtractDeviceHardwareWin32Error(hwErr1117, out extractedCode) && extractedCode == 1117,
                    "Must recognize Win32 ERROR_IO_DEVICE (0x8007045D)");
                Assert(SafeCopier.TryExtractDeviceHardwareWin32Error(hwErr1167, out extractedCode) && extractedCode == 1167,
                    "Must recognize Win32 ERROR_DEVICE_NOT_CONNECTED (0x8007048F)");
                Assert(SafeCopier.TryExtractDeviceHardwareWin32Error(new DriveNotFoundException("H:\\"), out extractedCode) && extractedCode == 1167,
                    "Must recognize DriveNotFoundException as device disconnect");
                Assert(!SafeCopier.TryExtractDeviceHardwareWin32Error(normalNotFound, out extractedCode)
                    && !SafeCopier.TryExtractDeviceHardwareWin32Error(diskFullErr, out extractedCode),
                    "Must NOT misclassify FileNotFoundException or DiskFull as source hardware failure");

                // 71a. Single transient hardware error recovers on automatic retry
                string t71Src = Path.Combine(testRoot, "t71_src");
                Directory.CreateDirectory(t71Src);
                List<MediaItem> t71Items = new List<MediaItem>();
                for (int idx = 0; idx < 6; idx++)
                {
                    string fp = Path.Combine(t71Src, string.Format("DSC_{0:D4}.NEF", idx + 1));
                    byte[] data = new byte[128 * 1024 + idx * 17];
                    for (int b = 0; b < data.Length; b += 257) data[b] = (byte)((idx * 31 + b) & 0xFF);
                    File.WriteAllBytes(fp, data);
                    t71Items.Add(new MediaItem
                    {
                        SourcePath = fp,
                        SourceRoot = t71Src,
                        FileName = Path.GetFileName(fp),
                        Category = MediaCategories.NEF,
                        SizeBytes = data.Length
                    });
                }

                string t71DstTransient = Path.Combine(testRoot, "t71_dst_transient");
                int transientInjectedCount = 0;
                SafeCopier t71TransientCopier = new SafeCopier();
                t71TransientCopier.DiagnosticRetryDelayMs = 5;
                t71TransientCopier.DiagnosticSourceOfflineCheck = delegate(string p) { return false; };
                t71TransientCopier.DiagnosticSourceFaultInjector = delegate(string p)
                {
                    if (p.EndsWith("DSC_0002.NEF", StringComparison.OrdinalIgnoreCase) && Interlocked.Increment(ref transientInjectedCount) == 1)
                        return new IOException("设备硬件出现致命错误，导致请求失败。", unchecked((int)0x800701E3));
                    return null;
                };
                CopyExecutionResult t71TransientRes = t71TransientCopier.Execute(
                    t71Items, t71DstTransient, null, "copy", "strict", false, new IngestRules(),
                    CancellationToken.None, null, null);
                Assert(t71TransientRes.Succeeded && t71TransientRes.SuccessCount == 6 && t71TransientRes.ErrorCount == 0
                    && !t71TransientRes.CircuitBreakerTripped && transientInjectedCount >= 2,
                    "Single transient 0x800701E3 source error must auto-retry once and succeed cleanly without tripping breaker");

                // 71b. 3 consecutive hardware errors in Decoupled SSD pipeline trip breaker, preserve file #1, never touch #5/#6, exclude ABORTED from MHL
                string t71DstTrip = Path.Combine(testRoot, "t71_dst_trip");
                HashSet<string> t71TouchedAfterTrip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                SafeCopier t71TripCopier = new SafeCopier();
                t71TripCopier.DiagnosticRetryDelayMs = 5;
                t71TripCopier.DiagnosticSourceOfflineCheck = delegate(string p) { return false; };
                t71TripCopier.DiagnosticSourceFaultInjector = delegate(string p)
                {
                    string fn = Path.GetFileName(p) ?? "";
                    if (fn == "DSC_0005.NEF" || fn == "DSC_0006.NEF")
                    {
                        lock (t71TouchedAfterTrip) { t71TouchedAfterTrip.Add(fn); }
                    }
                    if (fn == "DSC_0002.NEF" || fn == "DSC_0003.NEF" || fn == "DSC_0004.NEF")
                        return new IOException("设备硬件出现致命错误，导致请求失败。", unchecked((int)0x800701E3));
                    return null;
                };
                CopyExecutionResult t71TripRes = t71TripCopier.Execute(
                    t71Items, t71DstTrip, null, "copy", "strict", true, new IngestRules(),
                    CancellationToken.None, null, null);
                Assert(!t71TripRes.Succeeded && t71TripRes.CircuitBreakerTripped
                    && t71TripRes.SuccessCount == 1
                    && t71TripRes.ErrorCount == 5
                    && t71TripRes.CircuitBreakerAbortedCount == 2
                    && t71TripRes.FailedItems.Count == 5
                    && t71TouchedAfterTrip.Count == 0
                    && File.Exists(Path.Combine(t71DstTrip, "NEF", "DSC_0001.NEF")),
                    string.Format("3 consecutive source hardware errors must trip breaker without touching items #5/#6 (succ={0}, err={1}, aborted={2}, touched={3})",
                        t71TripRes.SuccessCount, t71TripRes.ErrorCount, t71TripRes.CircuitBreakerAbortedCount, t71TouchedAfterTrip.Count));
                string t71ManifestTxt = File.ReadAllText(t71TripRes.ReportPath, Encoding.UTF8);
                string t71MhlXml = File.ReadAllText(t71TripRes.MhlReportPath, Encoding.UTF8);
                Assert(t71ManifestTxt.Contains("源卡熔断告警") && t71ManifestTxt.Contains("ABORTED_SOURCE_OFFLINE")
                    && t71MhlXml.Contains("DSC_0001.NEF") && !t71MhlXml.Contains("ABORTED") && !t71MhlXml.Contains("DSC_0005.NEF"),
                    "Manifest must log circuit-breaker alert & ABORTED_SOURCE_OFFLINE while ASC MHL only emits valid 64-char SHA-256 hashes");

                // 71c. Immediate trip on file #1 when source root is offline (0 retries, never touches #2..#6)
                string t71DstOffline = Path.Combine(testRoot, "t71_dst_offline");
                int offlineInjectCalls = 0;
                SafeCopier t71OfflineCopier = new SafeCopier();
                t71OfflineCopier.DiagnosticRetryDelayMs = 5;
                t71OfflineCopier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Hdd; };
                t71OfflineCopier.DiagnosticSourceOfflineCheck = delegate(string p) { return true; };
                t71OfflineCopier.DiagnosticSourceFaultInjector = delegate(string p)
                {
                    Interlocked.Increment(ref offlineInjectCalls);
                    return new IOException("设备未连接", unchecked((int)0x8007048F));
                };
                CopyExecutionResult t71OfflineRes = t71OfflineCopier.Execute(
                    t71Items, t71DstOffline, null, "copy", "strict", false, new IngestRules(),
                    CancellationToken.None, null, null);
                Assert(t71OfflineRes.CircuitBreakerTripped && t71OfflineRes.ErrorCount == 6
                    && t71OfflineRes.CircuitBreakerAbortedCount == 5 && offlineInjectCalls == 1,
                    string.Format("Offline source root must trip immediately on first file with 0 retries (calls={0}, aborted={1})",
                        offlineInjectCalls, t71OfflineRes.CircuitBreakerAbortedCount));

                // 71d. Alternating RAM-cached SKIPPED_IDENTICAL + dead-card hardware errors must trip at 5 total hardware errors
                string t71AltSrc = Path.Combine(testRoot, "t71_alt_src");
                string t71AltDst = Path.Combine(testRoot, "t71_alt_dst");
                Directory.CreateDirectory(t71AltSrc);
                Directory.CreateDirectory(Path.Combine(t71AltDst, "NEF"));
                List<MediaItem> t71AltItems = new List<MediaItem>();
                for (int idx = 0; idx < 12; idx++)
                {
                    string fn = string.Format("ALT_{0:D4}.NEF", idx);
                    string sp = Path.Combine(t71AltSrc, fn);
                    string dp = Path.Combine(t71AltDst, "NEF", fn);
                    byte[] payload = Encoding.UTF8.GetBytes("alt-payload-" + idx);
                    File.WriteAllBytes(sp, payload);
                    File.WriteAllBytes(dp, payload); // Pre-populate target so healthy items dedup-skip
                    t71AltItems.Add(new MediaItem
                    {
                        SourcePath = sp,
                        SourceRoot = t71AltSrc,
                        FileName = fn,
                        Category = MediaCategories.NEF,
                        SizeBytes = payload.Length
                    });
                }
                int altTouchedTail = 0;
                SafeCopier t71AltCopier = new SafeCopier();
                t71AltCopier.DiagnosticRetryDelayMs = 1;
                t71AltCopier.DiagnosticSourceOfflineCheck = delegate(string p) { return false; };
                t71AltCopier.DiagnosticSourceFaultInjector = delegate(string p)
                {
                    string fn = Path.GetFileNameWithoutExtension(p) ?? "";
                    int num = int.Parse(fn.Substring(4));
                    if (num >= 10) Interlocked.Increment(ref altTouchedTail);
                    if ((num % 2) == 1)
                        return new IOException("设备硬件出现致命错误，导致请求失败。", unchecked((int)0x800701E3));
                    return null;
                };
                CopyExecutionResult t71AltRes = t71AltCopier.Execute(
                    t71AltItems, t71AltDst, null, "copy", "strict", false, new IngestRules(),
                    CancellationToken.None, null, null);
                Assert(t71AltRes.CircuitBreakerTripped && t71AltRes.SkippedCount == 5
                    && t71AltRes.CircuitBreakerAbortedCount == 2 && altTouchedTail == 0,
                    string.Format("Alternating skipped + hardware-error items must trip at 5 total hardware errors without touching tail (skip={0}, aborted={1}, tailTouched={2})",
                        t71AltRes.SkippedCount, t71AltRes.CircuitBreakerAbortedCount, altTouchedTail));

                // 71e. Multi-card concurrent isolation: failing Card A trips its breaker while healthy Card B completes 100%
                string t71CardA = Path.Combine(testRoot, "t71_cardA");
                string t71CardB = Path.Combine(testRoot, "t71_cardB");
                string t71McDst = Path.Combine(testRoot, "t71_mc_dst");
                Directory.CreateDirectory(t71CardA);
                Directory.CreateDirectory(t71CardB);
                List<MediaItem> t71McItems = new List<MediaItem>();
                for (int idx = 0; idx < 4; idx++)
                {
                    string fa = Path.Combine(t71CardA, string.Format("A_{0:D2}.NEF", idx));
                    string fb = Path.Combine(t71CardB, string.Format("B_{0:D2}.NEF", idx));
                    byte[] da = Encoding.UTF8.GetBytes("cardA-" + idx);
                    byte[] db = Encoding.UTF8.GetBytes("cardB-" + idx);
                    File.WriteAllBytes(fa, da);
                    File.WriteAllBytes(fb, db);
                    t71McItems.Add(new MediaItem { SourcePath = fa, SourceRoot = t71CardA, SourceLabel = "CardA", FileName = Path.GetFileName(fa), Category = MediaCategories.NEF, SizeBytes = da.Length });
                    t71McItems.Add(new MediaItem { SourcePath = fb, SourceRoot = t71CardB, SourceLabel = "CardB", FileName = Path.GetFileName(fb), Category = MediaCategories.NEF, SizeBytes = db.Length });
                }
                int cardATailTouched = 0;
                SafeCopier t71McCopier = new SafeCopier();
                t71McCopier.DiagnosticRetryDelayMs = 5;
                t71McCopier.DiagnosticSourceOfflineCheck = delegate(string p) { return false; };
                t71McCopier.DiagnosticSourceFaultInjector = delegate(string p)
                {
                    if (p.IndexOf("t71_cardA", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (p.EndsWith("A_03.NEF", StringComparison.OrdinalIgnoreCase))
                            Interlocked.Increment(ref cardATailTouched);
                        return new IOException("设备硬件出现致命错误，导致请求失败。", unchecked((int)0x800701E3));
                    }
                    return null;
                };
                IngestRules t71McRules = new IngestRules { MultiCardIoMode = "parallel" };
                CopyExecutionResult t71McRes = t71McCopier.Execute(
                    t71McItems, t71McDst, null, "copy", "strict", false, t71McRules,
                    CancellationToken.None, null, null,
                    delegate(MediaItem mi) { return mi.SourceLabel; });
                Assert(t71McRes.CircuitBreakerTripped && t71McRes.SuccessCount == 4
                    && t71McRes.ErrorCount == 4 && t71McRes.CircuitBreakerAbortedCount == 1 && cardATailTouched == 0,
                    string.Format("Multi-card circuit breaker must isolate failing Card A while healthy Card B completes 4/4 (succ={0}, err={1}, aborted={2}, tail={3})",
                        t71McRes.SuccessCount, t71McRes.ErrorCount, t71McRes.CircuitBreakerAbortedCount, cardATailTouched));

                // ---------------------------------------------------------
                // 72. Effective Average Speed Calculation on Partial/Failed/Healthy Batches
                // ---------------------------------------------------------
                Console.WriteLine("[72] Testing Error-Batch & Healthy-Batch Effective Average Speed Calculation...");
                long planned38Gb = (long)(38.59 * 1024.0 * 1024.0 * 1024.0);
                long processed381Gb = (long)(3.81 * 1024.0 * 1024.0 * 1024.0);
                CopyExecutionResult partialFailRes = new CopyExecutionResult
                {
                    SkippedCount = 79,
                    ErrorCount = 132,
                    BytesProcessed = processed381Gb,
                    ElapsedSeconds = 14.3
                };
                double partialSpeed = SafeCopier.ComputeEffectiveAverageSpeedBytesPerSec(partialFailRes, planned38Gb);
                double expectedPartialSpeed = processed381Gb / 14.3;
                Assert(Math.Abs(partialSpeed - expectedPartialSpeed) < 1024.0 && partialSpeed < 500.0 * 1024 * 1024,
                    string.Format("Partial-fail batch speed must use actual BytesProcessed (~273 MB/s), NOT inflated 2.70 GB/s (got {0:0.0} MB/s)",
                        partialSpeed / (1024.0 * 1024.0)));

                CopyExecutionResult zeroProcessedFailRes = new CopyExecutionResult
                {
                    ErrorCount = 10,
                    CircuitBreakerTripped = true,
                    BytesProcessed = 0,
                    ElapsedSeconds = 2.5
                };
                Assert(SafeCopier.ComputeEffectiveAverageSpeedBytesPerSec(zeroProcessedFailRes, planned38Gb) == 0.0,
                    "Total-failure batch with 0 BytesProcessed must report 0 speed (not plannedTotal/elapsed)");

                CopyExecutionResult healthyRes = new CopyExecutionResult
                {
                    SuccessCount = 211,
                    ErrorCount = 0,
                    BytesProcessed = planned38Gb,
                    ElapsedSeconds = 73.1
                };
                double healthySpeed = SafeCopier.ComputeEffectiveAverageSpeedBytesPerSec(healthyRes, planned38Gb);
                Assert(Math.Abs(healthySpeed - (planned38Gb / 73.1)) < 1024.0,
                    "Healthy batch must accurately compute BytesProcessed / ElapsedSeconds");

                // ---------------------------------------------------------
                // 73. Duplicate-Archive Misclick Guard & Relative Time Formatting
                // ---------------------------------------------------------
                Console.WriteLine("[73] Testing Duplicate-Archive Guard (Session/History/Deleted/Secondary/Append) & Relative Time Formatting...");
                DateTime t73Now = new DateTime(2026, 12, 11, 4, 30, 0, DateTimeKind.Utc);
                string rel18s = IngestHistoryStore.FormatRelativeArchiveTime(t73Now.AddSeconds(-18), t73Now);
                string rel3m12s = IngestHistoryStore.FormatRelativeArchiveTime(t73Now.AddMinutes(-3).AddSeconds(-12), t73Now);
                string rel2h15m = IngestHistoryStore.FormatRelativeArchiveTime(t73Now.AddHours(-2).AddMinutes(-15), t73Now);
                string rel2d = IngestHistoryStore.FormatRelativeArchiveTime(t73Now.AddDays(-2), t73Now);
                Assert(rel18s.StartsWith("18 秒前（", StringComparison.Ordinal)
                    && rel3m12s.StartsWith("3 分 12 秒前（", StringComparison.Ordinal)
                    && rel2h15m.StartsWith("2 小时 15 分钟前（", StringComparison.Ordinal)
                    && rel2d.StartsWith("2 天前（", StringComparison.Ordinal),
                    string.Format("Relative archive time formatting mismatch: {0} | {1} | {2} | {3}", rel18s, rel3m12s, rel2h15m, rel2d));

                string t73HistPath = Path.Combine(testRoot, "t73_history.json");
                string t73Target = Path.Combine(testRoot, "t73_target_dir");
                string t73OtherTarget = Path.Combine(testRoot, "t73_other_target");
                Directory.CreateDirectory(Path.Combine(t73Target, "NEF"));
                for (int fIdx = 1; fIdx <= 4; fIdx++)
                    File.WriteAllBytes(Path.Combine(t73Target, "NEF", string.Format("DSC_730{0}.NEF", fIdx)), new byte[] { 1, 2, 3, (byte)fIdx });
                List<MediaItem> t73Batch = new List<MediaItem>();
                for (int idx = 1; idx <= 4; idx++)
                {
                    t73Batch.Add(new MediaItem
                    {
                        FileName = string.Format("DSC_730{0}.NEF", idx),
                        Category = MediaCategories.NEF,
                        SizeBytes = 10000000 + idx * 100,
                        ModifiedUnixSeconds = 1796900000 + idx * 10
                    });
                }
                SessionArchiveSnapshot t73Snap = IngestHistoryStore.BuildSessionArchiveSnapshot(t73Batch, t73Target, "", t73Now.AddSeconds(-15));
                IngestHistoryStore.RecordBatchArchiveToFile(t73HistPath, t73Batch, t73Target, "", "copy");

                // 73a. Immediate repeat click -> prompts with exact seconds & recommends verify
                DuplicateArchivePromptInfo p73Repeat = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch, t73Target, "", false, false, t73Snap, t73HistPath, t73Now, true);
                Assert(p73Repeat.ShouldPrompt && p73Repeat.IsExactFullMatch && !p73Repeat.NeedsSecondaryBackfill
                    && p73Repeat.RelativeTimeText.StartsWith("15 秒前（", StringComparison.Ordinal),
                    "Immediate repeat click on archived dir must trigger duplicate-archive prompt with exact seconds");

                // 73b. Retry batch must NOT be blocked
                DuplicateArchivePromptInfo p73Retry = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch, t73Target, "", false, true, t73Snap, t73HistPath, t73Now, true);
                Assert(!p73Retry.ShouldPrompt, "Retry-failed batch must never trigger duplicate-archive prompt");

                // 73c. Newly enabled secondary disk flags NeedsSecondaryBackfill=true
                DuplicateArchivePromptInfo p73SecBackfill = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch, t73Target, Path.Combine(testRoot, "t73_sec"), true, false, t73Snap, t73HistPath, t73Now, true);
                Assert(p73SecBackfill.ShouldPrompt && p73SecBackfill.NeedsSecondaryBackfill,
                    "Repeat click with newly enabled secondary target must flag NeedsSecondaryBackfill");

                // 73d. Different target directory must NOT prompt
                DuplicateArchivePromptInfo p73DiffDir = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch, t73OtherTarget, "", false, false, t73Snap, t73HistPath, t73Now, false);
                Assert(!p73DiffDir.ShouldPrompt, "Archiving same card to a different directory must NOT prompt");

                // 73e. Persistent history fallback (null session snapshot) catches exact, subset, and 80% append, but skips purely-new selection
                DuplicateArchivePromptInfo p73HistFallback = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch.Take(3).ToList(), t73Target, "", false, false, null, t73HistPath, DateTime.UtcNow, true);
                Assert(p73HistFallback.ShouldPrompt && p73HistFallback.IsExactFullMatch && p73HistFallback.MatchedSelectedCount == 3,
                    "History fallback must catch subset of already-archived items to same target dir");

                MediaItem t73NewFile = new MediaItem { FileName = "DSC_7399.NEF", Category = MediaCategories.NEF, SizeBytes = 12345678, ModifiedUnixSeconds = 1796909999 };
                List<MediaItem> t73WithAppend = new List<MediaItem>(t73Batch);
                t73WithAppend.Add(t73NewFile);
                DuplicateArchivePromptInfo p73Append = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73WithAppend, t73Target, "", false, false, null, t73HistPath, DateTime.UtcNow, true);
                Assert(p73Append.ShouldPrompt && !p73Append.IsExactFullMatch && p73Append.MatchedSelectedCount == 4 && p73Append.TotalSelectedCount == 5,
                    "80%+ overlap with archived directory must prompt to verify & select only new files");

                DuplicateArchivePromptInfo p73OnlyNew = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    new List<MediaItem> { t73NewFile }, t73Target, "", false, false, null, t73HistPath, DateTime.UtcNow, true);
                Assert(!p73OnlyNew.ShouldPrompt, "Selecting ONLY genuinely new unarchived items must NOT trigger duplicate prompt");

                // 73f. Externally deleted target directory must NOT prompt!
                Directory.Delete(t73Target, true);
                DuplicateArchivePromptInfo p73Deleted = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t73Batch, t73Target, "", false, false, t73Snap, t73HistPath, t73Now, true);
                Assert(!p73Deleted.ShouldPrompt, "Externally deleted target directory must clear duplicate-archive prompt");

                // ---------------------------------------------------------
                // 74. Safe Iterative ProbeExistingFiles & Other-Only Card Strict Hiding
                // ---------------------------------------------------------
                Console.WriteLine("[74] Testing Safe Iterative Target Probe & Other-Only Card Strict Hiding...");
                string t74Dir = Path.Combine(testRoot, "t74_probe_dir");
                TargetDirectoryVerifier.DirectoryProbeResult p74Missing = TargetDirectoryVerifier.ProbeExistingFiles(t74Dir, 1000, null);
                Assert(!p74Missing.DirectoryExists && p74Missing.FileCount == 0,
                    "Non-existent directory must probe as DirectoryExists=false, FileCount=0");

                Directory.CreateDirectory(Path.Combine(t74Dir, "SubA"));
                Directory.CreateDirectory(Path.Combine(t74Dir, "SubB"));
                for (int idx = 0; idx < 7; idx++)
                    File.WriteAllBytes(Path.Combine(t74Dir, idx < 4 ? "SubA" : "SubB", "F_" + idx + ".NEF"), new byte[] { 1, 2 });
                File.WriteAllBytes(Path.Combine(t74Dir, "SubA", "INCOMPLETE.NEF" + SafeCopier.TempPartSuffix), new byte[] { 9 });
                TargetDirectoryVerifier.DirectoryProbeResult p74Full = TargetDirectoryVerifier.ProbeExistingFiles(t74Dir, 1000, null);
                Assert(p74Full.DirectoryExists && p74Full.FileCount == 7 && !p74Full.Capped,
                    string.Format("ProbeExistingFiles must count nested real files and skip .nxpart (got {0})", p74Full.FileCount));
                TargetDirectoryVerifier.DirectoryProbeResult p74Capped = TargetDirectoryVerifier.ProbeExistingFiles(t74Dir, 5, null);
                Assert(p74Capped.DirectoryExists && p74Capped.FileCount == 5 && p74Capped.Capped,
                    "ProbeExistingFiles must stop at cap and flag Capped=true");

                // Other-only card containing camera sidecars (.XML/.NP3/.THM), standalone .WAV & junk .TXT
                string t74OtherOnlyCard = Path.Combine(testRoot, "t74_other_only_card");
                Directory.CreateDirectory(t74OtherOnlyCard);
                File.WriteAllText(Path.Combine(t74OtherOnlyCard, "MEDIAPRO.XML"), "<xml/>");
                File.WriteAllBytes(Path.Combine(t74OtherOnlyCard, "CUSTOM.NP3"), new byte[] { 1, 2, 3 });
                File.WriteAllBytes(Path.Combine(t74OtherOnlyCard, "CLIP01.THM"), new byte[] { 4, 5, 6 });
                File.WriteAllBytes(Path.Combine(t74OtherOnlyCard, "VOICE01.WAV"), new byte[] { 7, 8, 9 });
                File.WriteAllText(Path.Combine(t74OtherOnlyCard, "NIKON001.DSC"), "dsc");
                ScanResult t74Scan = MediaScanner.Scan(t74OtherOnlyCard, new IngestRules(), CancellationToken.None, null);
                Assert(t74Scan.Items.Count == 5, "Other-only card scan must discover all 5 files");
                int t74VisibleWhenHidden = 0;
                foreach (MediaItem it in t74Scan.Items)
                {
                    if (!MediaScanner.IsHiddenOtherMedia(it, true))
                        t74VisibleWhenHidden++;
                }
                Assert(t74VisibleWhenHidden == 0,
                    string.Format("Card containing only Other files (.XML/.NP3/.THM/.WAV/.DSC) must have 0 visible items when HideOtherCategoryCard=true (got {0})", t74VisibleWhenHidden));

                // ---------------------------------------------------------
                // 75. USB 2 MB Gentle Read + 8 MB Aggregated WriteThrough & NAS Network Fallback
                // ---------------------------------------------------------
                Console.WriteLine("[75] Testing USB 2 MB Gentle Read + 8 MB Write Aggregation & NAS Network Fallback...");
                byte[] t75Payload = new byte[10 * 1024 * 1024 + 123];
                for (int bi = 0; bi < t75Payload.Length; bi += 997) t75Payload[bi] = (byte)((bi * 13) & 0xFF);
                string t75ExpectedSha;
                using (System.Security.Cryptography.SHA256 refSha = System.Security.Cryptography.SHA256.Create())
                {
                    t75ExpectedSha = BitConverter.ToString(refSha.ComputeHash(t75Payload)).Replace("-", "").ToLowerInvariant();
                }
                using (CountingReadStream crs = new CountingReadStream(t75Payload))
                using (System.Security.Cryptography.SHA256 aggSha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] buf8M = new byte[8 * 1024 * 1024];
                    int agg1 = SafeCopier.ReadAggregatedChunk(crs, buf8M, buf8M.Length, SafeCopier.UsbSafeReadChunkBytes, CancellationToken.None, null);
                    Assert(agg1 == 8 * 1024 * 1024, "First aggregated read must fill full 8 MB buffer, got " + agg1);
                    Assert(crs.MaxReadRequested <= SafeCopier.UsbSafeReadChunkBytes && crs.ReadCallCount == 4,
                        string.Format("8 MB aggregation over 2 MB USB cap must issue 4 reads <= 2 MB (calls={0}, maxReq={1})", crs.ReadCallCount, crs.MaxReadRequested));
                    aggSha.TransformBlock(buf8M, 0, agg1, null, 0);

                    int agg2 = SafeCopier.ReadAggregatedChunk(crs, buf8M, buf8M.Length, SafeCopier.UsbSafeReadChunkBytes, CancellationToken.None, null);
                    Assert(agg2 == (2 * 1024 * 1024 + 123), "Second aggregated read must return remaining 2 MB + 123 bytes, got " + agg2);
                    Assert(crs.MaxReadRequested <= SafeCopier.UsbSafeReadChunkBytes,
                        "Every individual Stream.Read call must remain <= 2 MB cap");
                    aggSha.TransformBlock(buf8M, 0, agg2, null, 0);
                    aggSha.TransformFinalBlock(new byte[0], 0, 0);
                    string aggHex = BitConverter.ToString(aggSha.Hash).Replace("-", "").ToLowerInvariant();
                    Assert(string.Equals(aggHex, t75ExpectedSha, StringComparison.OrdinalIgnoreCase),
                        "Aggregated read SHA-256 must match source bytes bit-for-bit");
                }

                // NAS/Network fallback under strict mode: disables per-chunk WriteThrough & decoupled overlap, still verifies SHA-256 & emits MHL
                string t75NasSrc = Path.Combine(testRoot, "t75_nas_src");
                string t75NasDst = Path.Combine(testRoot, "t75_nas_dst");
                Directory.CreateDirectory(t75NasSrc);
                File.WriteAllBytes(Path.Combine(t75NasSrc, "NAS1.NEF"), Encoding.ASCII.GetBytes("NAS_STRICT_VERIFY_1"));
                File.WriteAllBytes(Path.Combine(t75NasSrc, "NAS2.NEF"), Encoding.ASCII.GetBytes("NAS_STRICT_VERIFY_2"));
                List<MediaItem> t75NasItems = MediaScanner.Scan(t75NasSrc, new IngestRules(), CancellationToken.None).Items;
                SafeCopier t75NasCopier = new SafeCopier();
                t75NasCopier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Network; };
                CopyExecutionResult t75NasRes = t75NasCopier.Execute(
                    t75NasItems, t75NasDst, null, "copy", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t75NasRes.Succeeded && t75NasRes.SuccessCount == 2
                    && !t75NasRes.UsedPrimaryWriteThrough && !t75NasRes.UsedDecoupledPipeline && !t75NasRes.UsedFastNoReadback
                    && File.Exists(t75NasRes.MhlReportPath),
                    "NAS/Network strict fallback must disable chunk WriteThrough & decoupled overlap while preserving physical verify and MHL");
                string t75NasTxt = File.ReadAllText(t75NasRes.ReportPath, Encoding.UTF8);
                Assert(t75NasTxt.Contains("网络盘文件尾强制刷盘") && t75NasTxt.Contains("COPIED_VERIFIED"),
                    "NAS fallback manifest must record network end-of-file flush policy and COPIED_VERIFIED");

                // ---------------------------------------------------------
                // 76. Fast Mode on SSD (1-Worker Decoupled Async Flush+Commit, Dual-Disk, Safe-Cut & Honest Reports)
                // ---------------------------------------------------------
                Console.WriteLine("[76] Testing Fast Mode on SSD (1-Worker Decoupled Async Flush+Commit, Dual-Disk, Safe-Cut & Honest Reports)...");
                string t76SrcA = Path.Combine(testRoot, "t76_src", "A");
                string t76SrcB = Path.Combine(testRoot, "t76_src", "B");
                string t76Pri = Path.Combine(testRoot, "t76_pri");
                string t76Sec = Path.Combine(testRoot, "t76_sec");
                Directory.CreateDirectory(t76SrcA);
                Directory.CreateDirectory(t76SrcB);
                byte[] t76Big = new byte[5 * 1024 * 1024 + 77];
                for (int bi = 0; bi < t76Big.Length; bi += 1009) t76Big[bi] = (byte)(bi & 0xFF);
                string t76F0 = Path.Combine(t76SrcA, "FAST_01.NEF");
                string t76F0Wav = Path.Combine(t76SrcA, "FAST_01.WAV");
                string t76F1 = Path.Combine(t76SrcB, "FAST_01.NEF"); // same-name collision across folders
                string t76F2 = Path.Combine(t76SrcA, "FAST_02.NEF");
                File.WriteAllBytes(t76F0, Encoding.ASCII.GetBytes("T76_FAST_FOLDER_A"));
                File.WriteAllBytes(t76F0Wav, Encoding.ASCII.GetBytes("T76_FAST_WAV"));
                File.WriteAllBytes(t76F1, Encoding.ASCII.GetBytes("T76_FAST_FOLDER_B_COLLISION"));
                File.WriteAllBytes(t76F2, t76Big);
                string t76BigExpectedSha = SafeCopier.ComputeSha256(t76F2, CancellationToken.None);
                List<MediaItem> t76Items = new List<MediaItem>
                {
                    new MediaItem { SourcePath = t76F0, FileName = "FAST_01.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t76F0).Length, PairedVoicePath = t76F0Wav, PairedVoiceSizeBytes = new FileInfo(t76F0Wav).Length, IsSelected = true },
                    new MediaItem { SourcePath = t76F1, FileName = "FAST_01.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t76F1).Length, IsSelected = true },
                    new MediaItem { SourcePath = t76F2, FileName = "FAST_02.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = new FileInfo(t76F2).Length, IsSelected = true }
                };
                SafeCopier t76Copier = new SafeCopier();
                t76Copier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Ssd; };
                CopyExecutionResult t76Res = t76Copier.Execute(
                    t76Items, t76Pri, t76Sec, "cut", "buffered", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t76Res.Succeeded && t76Res.SuccessCount == 3 && t76Res.ErrorCount == 0 && t76Res.SecondaryErrorCount == 0
                    && t76Res.UsedFastNoReadback && t76Res.UsedDecoupledPipeline && t76Res.DecoupledVerifyWorkers == 1
                    && !t76Res.UsedPrimaryWriteThrough && !t76Res.UsedSecondaryWriteThrough && !t76Res.UsedZeroCopyNativeVerify,
                    "Fast mode on SSD must use 1 decoupled Flush+Commit worker without WriteThrough or read-back verify");
                Assert(string.IsNullOrEmpty(t76Res.MhlReportPath)
                    && Directory.GetFiles(t76Pri, "*.mhl", SearchOption.AllDirectories).Length == 0
                    && Directory.GetFiles(t76Sec, "*.mhl", SearchOption.AllDirectories).Length == 0,
                    "Fast mode must NOT generate any .mhl file on primary or secondary");
                Assert(File.Exists(t76Res.ReportPath) && File.Exists(t76Res.CsvReportPath)
                    && Directory.GetFiles(t76Pri, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0
                    && Directory.GetFiles(t76Sec, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                    "Fast mode must generate TXT + CSV and leave zero .nxpart files");
                string t76Txt = File.ReadAllText(t76Res.ReportPath, Encoding.UTF8);
                string t76Csv = File.ReadAllText(t76Res.CsvReportPath, Encoding.UTF8);
                Assert(t76Txt.Contains("MOVED_FAST_NO_READBACK") && t76Txt.Contains("SECONDARY_FAST_NO_READBACK")
                    && t76Csv.Contains("MOVED_FAST_NO_READBACK") && t76Csv.Contains(t76BigExpectedSha)
                    && !t76Txt.Contains("COPIED_VERIFIED") && !t76Txt.Contains("MOVED_VERIFIED"),
                    "Fast mode reports must honestly record *_FAST_NO_READBACK and source SHA-256 without claiming VERIFIED");
                Assert(!File.Exists(t76F0) && !File.Exists(t76F0Wav) && !File.Exists(t76F1) && !File.Exists(t76F2)
                    && string.Equals(SafeCopier.ComputeSha256(Path.Combine(t76Pri, "NEF", "FAST_02.NEF"), CancellationToken.None), t76BigExpectedSha, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(SafeCopier.ComputeSha256(Path.Combine(t76Sec, "NEF", "FAST_02.NEF"), CancellationToken.None), t76BigExpectedSha, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(Path.Combine(t76Pri, "NEF", "FAST_01_1.NEF"))
                    && File.Exists(Path.Combine(t76Sec, "NEF", "FAST_01_1.NEF")),
                    "Fast SSD cut must commit exact file bytes on both disks, prevent collisions, and delete sources cleanly");

                // ---------------------------------------------------------
                // 77. Fast Mode on Slow Disk (HDD Sequential Batch Flush > 16 Files, Safe-Cut, ReadOnly & Cancel Cleanup)
                // ---------------------------------------------------------
                Console.WriteLine("[77] Testing Fast Mode on Slow Disk (HDD Batch Flush > 16 Files, Safe-Cut, ReadOnly & Cancel Cleanup)...");
                string t77Src = Path.Combine(testRoot, "t77_hdd_src");
                string t77SrcDup = Path.Combine(testRoot, "t77_hdd_src_dup");
                string t77Dst = Path.Combine(testRoot, "t77_hdd_dst");
                Directory.CreateDirectory(t77Src);
                Directory.CreateDirectory(t77SrcDup);
                List<MediaItem> t77Items = new List<MediaItem>();
                string t77LockedPath = null;
                string t77WavPath = Path.Combine(t77Src, "HDD_00.WAV");
                File.WriteAllBytes(t77WavPath, Encoding.ASCII.GetBytes("T77_HDD_PAIRED_WAV"));
                for (int idx = 0; idx < 19; idx++)
                {
                    string fn = string.Format("HDD_{0:D2}.NEF", idx);
                    string sp = Path.Combine(t77Src, fn);
                    byte[] payload = Encoding.ASCII.GetBytes("HDD_FAST_BATCH_PAYLOAD_" + idx);
                    File.WriteAllBytes(sp, payload);
                    if (idx == 5)
                    {
                        File.SetAttributes(sp, FileAttributes.ReadOnly);
                        t77LockedPath = sp;
                    }
                    t77Items.Add(new MediaItem
                    {
                        SourcePath = sp,
                        FileName = fn,
                        Category = MediaCategories.NEF,
                        Subcategory = "Standard",
                        SizeBytes = payload.Length,
                        PairedVoicePath = (idx == 0) ? t77WavPath : null,
                        PairedVoiceSizeBytes = (idx == 0) ? new FileInfo(t77WavPath).Length : 0,
                        IsSelected = true
                    });
                }
                // 20th file shares filename with HDD_01.NEF inside the same 16-file deferred batch -> tests seqInFlightReservedPaths!
                string t77DupPath = Path.Combine(t77SrcDup, "HDD_01.NEF");
                File.WriteAllBytes(t77DupPath, Encoding.ASCII.GetBytes("HDD_FAST_BATCH_COLLIDING_HDD_01"));
                t77Items.Insert(2, new MediaItem
                {
                    SourcePath = t77DupPath,
                    FileName = "HDD_01.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "Standard",
                    SizeBytes = new FileInfo(t77DupPath).Length,
                    IsSelected = true
                });

                SafeCopier t77Copier = new SafeCopier();
                t77Copier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Hdd; };
                CopyExecutionResult t77Res = t77Copier.Execute(
                    t77Items, t77Dst, null, "cut", "buffered", true, new IngestRules { KeepProtectedOnCut = true }, CancellationToken.None, null, null);
                try { if (t77LockedPath != null && File.Exists(t77LockedPath)) File.SetAttributes(t77LockedPath, FileAttributes.Normal); } catch { }
                Assert(t77Res.Succeeded && t77Res.UsedFastNoReadback && !t77Res.UsedDecoupledPipeline
                    && t77Res.SuccessCount == 20 && t77Res.ProtectedKeptCount == 1 && t77Res.ErrorCount == 0,
                    string.Format("HDD fast batch cut (>16 files) must succeed sequentially (succ={0}, kept={1}, err={2})",
                        t77Res.SuccessCount, t77Res.ProtectedKeptCount, t77Res.ErrorCount));
                Assert(string.IsNullOrEmpty(t77Res.MhlReportPath)
                    && Directory.GetFiles(t77Dst, "*.mhl", SearchOption.AllDirectories).Length == 0
                    && Directory.GetFiles(t77Dst, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0
                    && File.Exists(Path.Combine(t77Dst, "NEF", "HDD_01_1.NEF"))
                    && File.Exists(Path.Combine(t77Dst, "NEF", "HDD_00.WAV")),
                    "HDD fast batch must prevent in-batch .nxpart filename collisions, flush all 20 items cleanly, skip .mhl, and leave zero .nxpart");
                Assert(File.Exists(t77LockedPath) && !File.Exists(t77WavPath) && !File.Exists(t77DupPath)
                    && !File.Exists(Path.Combine(t77Src, "HDD_00.NEF")) && !File.Exists(Path.Combine(t77Src, "HDD_18.NEF")),
                    "HDD fast batch cut must preserve ReadOnly source and remove all unlocked sources + paired WAV after flush");
                string t77Txt = File.ReadAllText(t77Res.ReportPath, Encoding.UTF8);
                Assert(t77Txt.Contains("MOVED_FAST_NO_READBACK") && t77Txt.Contains("COPIED_FAST_LOCKED_KEPT")
                    && !t77Txt.Contains("COPIED_VERIFIED") && !t77Txt.Contains("MOVED_VERIFIED"),
                    "HDD fast batch manifest must honestly report *_FAST_NO_READBACK / COPIED_FAST_LOCKED_KEPT");

                // Mid-batch cancellation on HDD fast mode must dispose all open deferred FileStreams and leave zero .nxpart files
                string t77CancelSrc = Path.Combine(testRoot, "t77_cancel_src");
                string t77CancelDst = Path.Combine(testRoot, "t77_cancel_dst");
                Directory.CreateDirectory(t77CancelSrc);
                List<MediaItem> t77CancelItems = new List<MediaItem>();
                for (int idx = 0; idx < 6; idx++)
                {
                    string sp = Path.Combine(t77CancelSrc, "C_" + idx + ".NEF");
                    File.WriteAllBytes(sp, new byte[64 * 1024]);
                    t77CancelItems.Add(new MediaItem { SourcePath = sp, FileName = "C_" + idx + ".NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = 64 * 1024, IsSelected = true });
                }
                using (CancellationTokenSource t77Cts = new CancellationTokenSource())
                {
                    int seenFiles = 0;
                    CopyExecutionResult t77CancelRes = t77Copier.Execute(
                        t77CancelItems, t77CancelDst, null, "copy", "buffered", false, new IngestRules(), t77Cts.Token,
                        delegate(CopyProgressSnapshot snap)
                        {
                            if (snap != null && snap.CurrentIndex >= 3 && Interlocked.Increment(ref seenFiles) == 1)
                                t77Cts.Cancel();
                        }, null);
                    Assert(t77CancelRes.WasAborted
                        && Directory.GetFiles(t77CancelDst, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                        "Cancelling mid-batch in slow-disk fast mode must dispose open handles and remove all uncommitted .puddingpart files");
                }

                // ---------------------------------------------------------
                // 78. Standalone Pudding Isolation vs NXIngest & NXTranscode Coexistence
                // ---------------------------------------------------------
                Console.WriteLine("[78] Testing Pudding Standalone Isolation (Namespace, EnvVar, Suffixes, Cache & No-Transcoder Mode)...");
                Assert(typeof(SafeCopier).Namespace == "PuddingIngest.Core"
                    && SettingsStore.SettingsAppDataEnvVar == "PUDDING_SETTINGS_APPDATA"
                    && SafeCopier.TempPartSuffix == ".puddingpart"
                    && SafeCopier.TempBackupSuffix == ".puddingbak",
                    "Pudding core namespace, env var, and temp suffixes must be cleanly separated from NXIngest");

                Assert(SafeCopier.IsTempArtifactFileName("CLIP.NEV.puddingpart")
                    && SafeCopier.IsTempArtifactFileName("CLIP.NEV.puddingbak")
                    && SafeCopier.IsTempArtifactFileName("CLIP.NEV.nxpart")
                    && SafeCopier.IsTempArtifactFileName("CLIP.NEV.nxbak")
                    && !SafeCopier.IsTempArtifactFileName("CLIP.NEV"),
                    "IsTempArtifactFileName must recognize both Pudding and legacy NXIngest temp artifacts");

                // Setting NX_SETTINGS_APPDATA must NOT hijack Pudding's settings directory, and sibling NXIngest dir must NOT be auto-pulled
                string t78NxEnvBefore = Environment.GetEnvironmentVariable("NX_SETTINGS_APPDATA");
                string t78PuddingEnvBefore = Environment.GetEnvironmentVariable(SettingsStore.SettingsAppDataEnvVar);
                string t78IsolatedRoot = Path.Combine(testRoot, "t78_isolated_appdata");
                string t78FakeNxRoot = Path.Combine(testRoot, "t78_nx_override");
                Directory.CreateDirectory(Path.Combine(t78IsolatedRoot, "NXIngest"));
                File.WriteAllText(Path.Combine(t78IsolatedRoot, "NXIngest", "settings.json"), "{\"TargetRootDir\":\"Z:\\\\FromLegacyNX\"}");
                try
                {
                    Environment.SetEnvironmentVariable("NX_SETTINGS_APPDATA", t78FakeNxRoot);
                    Environment.SetEnvironmentVariable(SettingsStore.SettingsAppDataEnvVar, t78IsolatedRoot);
                    string puddingDir = SettingsStore.GetSettingsDirectory();
                    Assert(string.Equals(puddingDir, Path.Combine(t78IsolatedRoot, "Pudding"), StringComparison.OrdinalIgnoreCase),
                        "Pudding settings dir must honor PUDDING_SETTINGS_APPDATA and ignore NX_SETTINGS_APPDATA: " + puddingDir);
                    Assert(!File.Exists(Path.Combine(puddingDir, "settings.json")),
                        "Pudding must NOT silently auto-pull settings.json from sibling NXIngest directory");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("NX_SETTINGS_APPDATA", t78NxEnvBefore);
                    Environment.SetEnvironmentVariable(SettingsStore.SettingsAppDataEnvVar, t78PuddingEnvBefore);
                }

                // Pudding orphan cleanup removes .puddingpart while leaving NXIngest .nxpart untouched for safe coexistence
                string t78Src = Path.Combine(testRoot, "t78_coexist_src");
                string t78Dst = Path.Combine(testRoot, "t78_coexist_dst");
                Directory.CreateDirectory(t78Src);
                Directory.CreateDirectory(Path.Combine(t78Dst, "NEF"));
                File.WriteAllBytes(Path.Combine(t78Src, "COEXIST_01.NEF"), Encoding.ASCII.GetBytes("COEXIST_DATA_01"));
                string stalePuddingPart = Path.Combine(t78Dst, "NEF", "STALE.NEF" + SafeCopier.TempPartSuffix);
                string otherAppNxPart = Path.Combine(t78Dst, "NEF", "OTHER_APP.NEF" + SafeCopier.LegacyTempPartSuffix);
                File.WriteAllBytes(stalePuddingPart, new byte[] { 1, 2, 3 });
                File.WriteAllBytes(otherAppNxPart, new byte[] { 4, 5, 6 });
                List<MediaItem> t78Items = MediaScanner.Scan(t78Src, new IngestRules(), CancellationToken.None).Items;
                CopyExecutionResult t78Res = copier.Execute(t78Items, t78Dst, null, "copy", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t78Res.Succeeded && !File.Exists(stalePuddingPart) && File.Exists(otherAppNxPart),
                    "Pudding orphan cleanup must clean .puddingpart without touching legacy NXIngest .nxpart files");

                // ThumbCache directory is strictly under Pudding\ThumbCache
                string t78ThumbDir = IngestThumbnailService.GetThumbCacheDirectory();
                Assert(t78ThumbDir.IndexOf("Pudding", StringComparison.OrdinalIgnoreCase) >= 0
                    && t78ThumbDir.IndexOf("NXIngest", StringComparison.OrdinalIgnoreCase) < 0
                    && t78ThumbDir.IndexOf("NRAWBatchTranscoder", StringComparison.OrdinalIgnoreCase) < 0,
                    "Pudding ThumbCache must be isolated under Pudding\\ThumbCache: " + t78ThumbDir);

                // Standalone operation when no transcoder executable is present fails gracefully without throwing
                string t78MissingTxErr;
                bool t78TxSent = TranscoderBridge.SendToTranscoder(Path.Combine(testRoot, "missing_tx.exe"), t78Res.CopiedVideoRawPaths, "", false, out t78MissingTxErr);
                Assert(!t78TxSent && !string.IsNullOrEmpty(t78MissingTxErr),
                    "SendToTranscoder must fail gracefully with an informative error when no transcoder is installed");

                // Legacy JSON payload (serialized before namespace & palette rename) loads cleanly into PuddingIngest.Core.IngestSettings
                string t78LegacyJsonPath = Path.Combine(testRoot, "t78_pre_rename_settings.json");
                File.WriteAllText(t78LegacyJsonPath, "{\"SettingsVersion\":3,\"DarkTheme\":false,\"ThemeAccentId\":\"nikon\",\"WriteVerifyMode\":\"strict_writethrough\",\"TargetRootDir\":\"D:\\\\Archive\"}");
                IngestSettings t78LoadedLegacy = SettingsStore.LoadFromFile(t78LegacyJsonPath);
                Assert(!t78LoadedLegacy.DarkTheme && t78LoadedLegacy.ThemeAccentId == "pudding"
                    && t78LoadedLegacy.WriteVerifyMode == "strict" && t78LoadedLegacy.TargetRootDir == @"D:\Archive",
                    "Namespace & palette rename must remain 100% wire-compatible with existing settings JSON files");

                // ---------------------------------------------------------
                // 79. Startup Prompt-Only Drive Selection (No Auto-Scan) & Hot-Plug Merge Lifecycle
                // ---------------------------------------------------------
                Console.WriteLine("[79] Testing Startup Prompt-Only Drive Selection & Hot-Plug Merge Lifecycle...");
                List<DriveSourceInfo> t79Drives = new List<DriveSourceInfo>
                {
                    new DriveSourceInfo { Path = @"C:\", VolumeName = "OS", IsRemovable = false, IsEjectable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = @"D:\", VolumeName = "Data", IsRemovable = false, IsEjectable = false, HasNikonMedia = false },
                    new DriveSourceInfo { Path = @"G:\", VolumeName = "USB_STICK", IsRemovable = true, HasNikonMedia = false, VolumeSerialNumber = 1001u },
                    new DriveSourceInfo { Path = @"H:\", VolumeName = "NIKON Z 8", IsRemovable = true, HasNikonMedia = true, VolumeSerialNumber = 2002u }
                };
                List<DriveSourceInfo> t79Startup = DriveService.SelectStartupPromptDrives(t79Drives);
                Assert(t79Startup.Count == 2
                    && string.Equals(t79Startup[0].Path, @"H:\", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t79Startup[1].Path, @"G:\", StringComparison.OrdinalIgnoreCase),
                    "SelectStartupPromptDrives must exclude fixed drives and prioritize HasNikonMedia cards first");

                // When user subsequently scans H:\, MergePendingHotPlugDrives prunes H:\ while keeping G:\ prompted
                int t79Added;
                List<DriveSourceInfo> t79AfterScanH = DriveService.MergePendingHotPlugDrives(
                    t79Startup, null, t79Drives, new List<string> { @"H:\" }, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out t79Added);
                Assert(t79AfterScanH.Count == 1 && string.Equals(t79AfterScanH[0].Path, @"G:\", StringComparison.OrdinalIgnoreCase) && t79Added == 0,
                    "After scanning one startup-prompted card, only remaining unscanned card should stay pending");

                // When only fixed drives exist, SelectStartupPromptDrives returns empty
                List<DriveSourceInfo> t79FixedOnly = DriveService.SelectStartupPromptDrives(new List<DriveSourceInfo> { t79Drives[0], t79Drives[1] });
                Assert(t79FixedOnly.Count == 0, "Fixed drives alone must never trigger startup card prompt");

                // ---------------------------------------------------------
                // 80. EXIF SubSecTimeOriginal (0x9291) Millisecond Precision, Unified Flat NEF Timeline & Legacy GroupBurst JSON Compatibility
                // ---------------------------------------------------------
                Console.WriteLine("[80] Testing EXIF SubSec (0x9291) Millisecond Ordering, Unified NEF\\ Routing & Legacy GroupBurst JSON Ignore...");
                long subTicks00, subTicks08, subTicks5, subTicks083, subTicksBad;
                Assert(MediaMetadataParser.TryParseExifSubSecTicks(Encoding.ASCII.GetBytes("00\0"), out subTicks00) && subTicks00 == 0L
                    && MediaMetadataParser.TryParseExifSubSecTicks(Encoding.ASCII.GetBytes("08\0"), out subTicks08) && subTicks08 == 800000L
                    && MediaMetadataParser.TryParseExifSubSecTicks(Encoding.ASCII.GetBytes("5\0"), out subTicks5) && subTicks5 == 5000000L
                    && MediaMetadataParser.TryParseExifSubSecTicks(Encoding.ASCII.GetBytes("083\0"), out subTicks083) && subTicks083 == 830000L
                    && !MediaMetadataParser.TryParseExifSubSecTicks(Encoding.ASCII.GetBytes("  \0"), out subTicksBad),
                    "TryParseExifSubSecTicks must accurately parse 1/2/3-digit fractional EXIF sub-seconds and reject blanks");

                string t80Card = Path.Combine(testRoot, "t80_subsec_card");
                Directory.CreateDirectory(t80Card);

                // Even rapid 20 fps CH / PreCapture NEFs must keep exact millisecond timestamps yet stay unified under NEF\
                string[] t80SubSecs = new string[] { "05", "10", "15", "20", "25", "30" };
                for (int k = 0; k < t80SubSecs.Length; k++)
                {
                    ushort sm = (k < 3) ? (ushort)0x0021 : (ushort)0x0801;
                    File.WriteAllBytes(Path.Combine(t80Card, string.Format("RAPID_{0:D2}.NEF", k)),
                        MakeMinimalTiffWithExifAndMakerNote("2026:12:16 10:30:00", "AF-C", sm, false, 0, null, null, t80SubSecs[k]));
                }
                File.WriteAllBytes(Path.Combine(t80Card, "RAPID_00.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 5, 6 });

                IngestRules t80Rules = new IngestRules { GroupPixelShift = true, GroupFocusShift = true, MergeRawJpg = true };
                ScanResult t80Scan = MediaScanner.Scan(t80Card, t80Rules, CancellationToken.None);
                List<MediaItem> t80Nefs = t80Scan.Items.Where(x => x.Category == MediaCategories.NEF).OrderBy(x => x.ShootTime).ToList();
                Assert(t80Nefs.Count == 6, "Expected 6 NEF files, got " + t80Nefs.Count);
                for (int k = 0; k < t80Nefs.Count; k++)
                {
                    MediaItem it = t80Nefs[k];
                    Assert(it.FileName == string.Format("RAPID_{0:D2}.NEF", k), "SubSec millisecond sort order mismatch at index " + k);
                    Assert(it.HasSubSecTime && it.ShootTime.Millisecond == (k + 1) * 50,
                        string.Format("Expected HasSubSecTime=true and {0}ms, got {1}/{2}ms", (k + 1) * 50, it.HasSubSecTime, it.ShootTime.Millisecond));
                    Assert(it.Subcategory == "Standard" && !it.HasSpecialNefBadge,
                        "Rapid NEF must stay Standard without special Burst badge");
                    Assert(string.Equals(it.GetTargetRelativePath(t80Rules), Path.Combine("NEF", it.FileName), StringComparison.OrdinalIgnoreCase),
                        "Rapid NEF must route directly into NEF\\, got " + it.GetTargetRelativePath(t80Rules));
                }
                MediaItem t80Jpg = t80Scan.Items.First(x => x.FileName == "RAPID_00.JPG");
                Assert(string.Equals(t80Jpg.GetTargetRelativePath(t80Rules), Path.Combine("NEF", "RAPID_00.JPG"), StringComparison.OrdinalIgnoreCase),
                    "Paired JPG of rapid NEF with MergeRawJpg=true must route directly into NEF\\");

                // Legacy settings.json containing retired "GroupBurst": true must load cleanly without throwing
                string legacyBurstJson = Path.Combine(testRoot, "legacy_groupburst.json");
                File.WriteAllText(legacyBurstJson, "{\"SettingsVersion\":3,\"GroupPixelShift\":true,\"GroupFocusShift\":true,\"GroupBurst\":true,\"MergeRawJpg\":true}");
                IngestSettings legacyBurstSettings = PuddingIngest.Core.SettingsStore.LoadFromFile(legacyBurstJson);
                Assert(legacyBurstSettings != null && legacyBurstSettings.GroupPixelShift && legacyBurstSettings.GroupFocusShift && legacyBurstSettings.MergeRawJpg,
                    "SettingsStore must safely ignore retired GroupBurst key in legacy settings.json");

                // ---------------------------------------------------------
                // 81. History Path Probe 4-State Availability (Present / Emptied / Removed / Offline) & Atomic Batch Cleanup
                // ---------------------------------------------------------
                Console.WriteLine("[81] Testing History Probe 4-State Availability (Present/Emptied/Removed/Offline) & Batch Cleanup...");
                string t81HistFile = Path.Combine(testRoot, "t81_history.json");
                string t81PresentDir = Path.Combine(testRoot, "t81_present");
                string t81EmptiedDir = Path.Combine(testRoot, "t81_emptied");
                string t81RemovedDir = Path.Combine(testRoot, "t81_removed_missing");
                Directory.CreateDirectory(Path.Combine(t81PresentDir, "NEF"));
                File.WriteAllBytes(Path.Combine(t81PresentDir, "NEF", "DSC_9001.NEF"), new byte[] { 1, 2, 3, 4 });
                Directory.CreateDirectory(t81EmptiedDir);
                File.WriteAllText(Path.Combine(t81EmptiedDir, "Pudding_校验清单_20261216.txt"), "manifest only, no media");

                // Pick a guaranteed unused drive letter for the offline-disk probe test
                string t81OfflineDrive = "Z:\\";
                for (char dl = 'Z'; dl >= 'Q'; dl--)
                {
                    string cand = dl + ":\\";
                    if (!Directory.Exists(cand))
                    {
                        t81OfflineDrive = cand;
                        break;
                    }
                }
                string t81OfflineDir = Path.Combine(t81OfflineDrive, "Archive", "2026-12-16_Offline");

                List<MediaItem> t81Items = new List<MediaItem>
                {
                    new MediaItem { Category = MediaCategories.NEF, FileName = "DSC_9001.NEF", SizeBytes = 1024, ModifiedUnixSeconds = 1797400000 }
                };
                IngestHistoryStore.RecordBatchArchiveToFile(t81HistFile, t81Items, t81PresentDir, "", "copy",
                    new TransferHistoryMetadata { SuccessCount = 1, BytesProcessed = 1024, ElapsedSeconds = 1.0 });
                IngestHistoryStore.RecordBatchArchiveToFile(t81HistFile, t81Items, t81EmptiedDir, "", "copy",
                    new TransferHistoryMetadata { SuccessCount = 1, BytesProcessed = 1024, ElapsedSeconds = 1.0 });
                IngestHistoryStore.RecordBatchArchiveToFile(t81HistFile, t81Items, t81RemovedDir, "", "copy",
                    new TransferHistoryMetadata { SuccessCount = 1, BytesProcessed = 1024, ElapsedSeconds = 1.0 });
                IngestHistoryStore.RecordBatchArchiveToFile(t81HistFile, t81Items, t81OfflineDir, "", "copy",
                    new TransferHistoryMetadata { SuccessCount = 1, BytesProcessed = 1024, ElapsedSeconds = 1.0 });

                List<CardArchiveRecord> t81Recs = IngestHistoryStore.LoadAllRecordsFromFile(t81HistFile);
                Assert(t81Recs.Count == 4, "Expected 4 test history records, got " + t81Recs.Count);

                HistoryPathProbeSession t81Session = new HistoryPathProbeSession();
                List<CardArchiveRecord> t81StaleToClean = new List<CardArchiveRecord>();
                foreach (CardArchiveRecord t81Rec in t81Recs)
                {
                    HistoryRecordProbeResult pr = t81Session.ProbeRecord(t81Rec, false, CancellationToken.None);
                    if (string.Equals(t81Rec.TargetProjectDir, t81PresentDir, StringComparison.OrdinalIgnoreCase))
                    {
                        Assert(pr.TargetRootReachable && pr.TargetDirExists && pr.TargetDirHasContent
                            && pr.TargetAvailability == ArchiveTargetAvailability.VerifiedPresent,
                            "Present archive must probe as VerifiedPresent");
                    }
                    else if (string.Equals(t81Rec.TargetProjectDir, t81EmptiedDir, StringComparison.OrdinalIgnoreCase))
                    {
                        Assert(pr.TargetRootReachable && pr.TargetDirExists && !pr.TargetDirHasContent
                            && pr.TargetAvailability == ArchiveTargetAvailability.DeletedOrEmpty,
                            "Manifest-only emptied dir must probe as TargetDirExists=true + DeletedOrEmpty");
                        t81StaleToClean.Add(t81Rec);
                    }
                    else if (string.Equals(t81Rec.TargetProjectDir, t81RemovedDir, StringComparison.OrdinalIgnoreCase))
                    {
                        Assert(pr.TargetRootReachable && !pr.TargetDirExists && !pr.TargetDirHasContent
                            && pr.TargetAvailability == ArchiveTargetAvailability.DeletedOrEmpty,
                            "Removed dir on online drive must probe as TargetDirExists=false + DeletedOrEmpty");
                        t81StaleToClean.Add(t81Rec);
                    }
                    else if (string.Equals(t81Rec.TargetProjectDir, t81OfflineDir, StringComparison.OrdinalIgnoreCase))
                    {
                        Assert(!pr.TargetRootReachable && !pr.TargetDirExists
                            && pr.TargetAvailability == ArchiveTargetAvailability.TargetDiskOffline,
                            "Unplugged drive record must probe as TargetDiskOffline and NEVER be treated as stale");
                    }
                }
                Assert(t81StaleToClean.Count == 2, "Exactly 2 online stale records should be queued for cleanup");

                int t81Deleted = IngestHistoryStore.DeleteRecordsFromFile(t81HistFile, t81StaleToClean);
                Assert(t81Deleted == 2, "Batch cleanup must delete exactly 2 stale records, deleted " + t81Deleted);
                List<CardArchiveRecord> t81Remaining = IngestHistoryStore.LoadAllRecordsFromFile(t81HistFile);
                Assert(t81Remaining.Count == 2
                    && t81Remaining.Any(x => string.Equals(x.TargetProjectDir, t81PresentDir, StringComparison.OrdinalIgnoreCase))
                    && t81Remaining.Any(x => string.Equals(x.TargetProjectDir, t81OfflineDir, StringComparison.OrdinalIgnoreCase)),
                    "Batch cleanup must preserve both VerifiedPresent and TargetDiskOffline records");

                // ---------------------------------------------------------
                // 82. Transfer History Heatmap Builder (53-Week Grid, Daily Aggregation, Log Bucketing & Calendar Years)
                // ---------------------------------------------------------
                Console.WriteLine("[82] Testing Transfer History Heatmap Builder (53-Week Grid, Log Bucketing & Multi-Year)...");
                long t82GiB = 1024L * 1024L * 1024L;
                DateTime t82RefToday = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Local); // Wednesday

                // Intensity bucketing: empty, zero-byte active, single-day absolute fallback, and wide dynamic log-scaling
                Assert(HistoryHeatmapBuilder.ComputeIntensityLevel(0, 0, 0, 0, 0) == 0, "Zero batches must be level 0");
                Assert(HistoryHeatmapBuilder.ComputeIntensityLevel(1, 0, 0, 0, 0) == 1, "Active zero-byte batch must still be level 1");
                Assert(HistoryHeatmapBuilder.ComputeIntensityLevel(1, 1L * t82GiB, 1L * t82GiB, 1L * t82GiB, 1) == 1
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 10L * t82GiB, 10L * t82GiB, 10L * t82GiB, 1) == 2
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 40L * t82GiB, 40L * t82GiB, 40L * t82GiB, 1) == 3
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 200L * t82GiB, 200L * t82GiB, 200L * t82GiB, 1) == 4,
                    "Single-day fallback thresholds must scale cleanly across 1/10/40/200 GiB");
                Assert(HistoryHeatmapBuilder.ComputeIntensityLevel(1, 5L * t82GiB, 5L * t82GiB, 1800L * t82GiB, 6) == 1
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 25L * t82GiB, 5L * t82GiB, 1800L * t82GiB, 6) == 2
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 150L * t82GiB, 5L * t82GiB, 1800L * t82GiB, 6) == 3
                    && HistoryHeatmapBuilder.ComputeIntensityLevel(1, 1800L * t82GiB, 5L * t82GiB, 1800L * t82GiB, 6) == 4,
                    "Wide dynamic range (5 GiB .. 1800 GiB) must use log scaling so mid-sized shoots stay visually differentiated");

                List<CardArchiveRecord> t82Recs = new List<CardArchiveRecord>
                {
                    new CardArchiveRecord { ArchivedAtUtcTicks = new DateTime(2025, 8, 10, 10, 0, 0, DateTimeKind.Local).ToUniversalTime().Ticks, TotalBytes = 60L * t82GiB, SuccessCount = 120 },
                    new CardArchiveRecord { ArchivedAtUtcTicks = new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Local).ToUniversalTime().Ticks, TotalBytes = 5L * t82GiB, SuccessCount = 10 },
                    new CardArchiveRecord { ArchivedAtUtcTicks = new DateTime(2026, 12, 10, 14, 0, 0, DateTimeKind.Local).ToUniversalTime().Ticks, TotalBytes = 40L * t82GiB, SuccessCount = 80 },
                    new CardArchiveRecord { ArchivedAtUtcTicks = new DateTime(2026, 12, 14, 11, 0, 0, DateTimeKind.Local).ToUniversalTime().Ticks, TotalBytes = 120L * t82GiB, SuccessCount = 200 },
                    new CardArchiveRecord { ArchivedAtUtcTicks = new DateTime(2026, 12, 14, 16, 0, 0, DateTimeKind.Local).ToUniversalTime().Ticks, TotalBytes = 180L * t82GiB, SuccessCount = 300 }
                };

                List<int> t82Years = HistoryHeatmapBuilder.GetAvailableYears(t82Recs);
                Assert(t82Years.Count == 2 && t82Years[0] == 2026 && t82Years[1] == 2025,
                    "GetAvailableYears must return descending distinct local years");

                HistoryHeatmapSummary t82Rolling = HistoryHeatmapBuilder.Build(t82Recs, null, t82RefToday);
                Assert(t82Rolling.WeekColumns == 53 && t82Rolling.Cells.Count == 53 * 7,
                    "Rolling 12-month heatmap must span 53 weeks x 7 days");
                Assert(t82Rolling.ActiveDayCount == 3 && t82Rolling.TotalBatchCount == 4 && t82Rolling.TotalBytes == 345L * t82GiB,
                    "Rolling 12-month summary must exclude 2025-08-10 and aggregate 2026-12-14's 2 batches");
                Assert(t82Rolling.PeakDate.HasValue && t82Rolling.PeakDate.Value == new DateTime(2026, 12, 14) && t82Rolling.PeakDayBytes == 300L * t82GiB,
                    "Peak day must sum multiple batches on 2026-12-14 -> 300 GiB");

                HistoryHeatmapDayCell t82MonCell = t82Rolling.Cells.First(x => x.Date == new DateTime(2026, 12, 14));
                HistoryHeatmapDayCell t82FutureCell = t82Rolling.Cells.First(x => x.Date == new DateTime(2026, 12, 20));
                Assert(t82MonCell.Row == 0 && t82MonCell.BatchCount == 2 && t82MonCell.FileCount == 500 && t82MonCell.Level == 4,
                    "Monday 2026-12-14 must sit on row 0 with 2 batches, 500 files, and level 4");
                Assert(!t82FutureCell.IsInRange && t82FutureCell.Level == 0,
                    "Future days in the current week must be marked out-of-range");
                Assert(t82Rolling.MonthLabels.Count == 12 && t82Rolling.MonthLabels[0].Value == "1月" && t82Rolling.MonthLabels[11].Value == "12月",
                    "Rolling 12-month heatmap ending 2026-12-16 must show all 12 months 1月..12月 cleanly without skipping 1月");
                for (int mlIdx = 1; mlIdx < t82Rolling.MonthLabels.Count; mlIdx++)
                {
                    Assert(t82Rolling.MonthLabels[mlIdx].Key - t82Rolling.MonthLabels[mlIdx - 1].Key >= 3,
                        "Month labels must maintain at least 3 week columns spacing to prevent visual overlap");
                }

                HistoryHeatmapSummary t82Year2025 = HistoryHeatmapBuilder.Build(t82Recs, 2025, t82RefToday);
                Assert(t82Year2025.ActiveDayCount == 1 && t82Year2025.TotalBytes == 60L * t82GiB
                    && t82Year2025.PeakDate.HasValue && t82Year2025.PeakDate.Value == new DateTime(2025, 8, 10),
                    "Calendar year 2025 slice must isolate 2025 records cleanly");

                // ---------------------------------------------------------
                // 83. Renamer Recent/Favorite Directories Persistence & RenameItem Thumbnail Notification
                // ---------------------------------------------------------
                Console.WriteLine("[83] Testing Renamer Recent/Favorite Dir Persistence & RenameItem Thumbnail Binding...");
                string t83SettingsPath = Path.Combine(testRoot, "t83_renamer_settings.json");
                IngestSettings t83Set = IngestSettings.CreateDefault();
                t83Set.RecentRenamerDirs = IngestSettings.RecordRecentDirectory(t83Set.RecentRenamerDirs, @"D:\Footage\ClipA\", IngestSettings.MaxRecentRenamerDirs);
                t83Set.RecentRenamerDirs = IngestSettings.RecordRecentDirectory(t83Set.RecentRenamerDirs, @"D:\Footage\ClipB", IngestSettings.MaxRecentRenamerDirs);
                t83Set.RecentRenamerDirs = IngestSettings.RecordRecentDirectory(t83Set.RecentRenamerDirs, @"D:\Footage\ClipA", IngestSettings.MaxRecentRenamerDirs);
                bool t83FavNow;
                t83Set.FavoriteRenamerDirs = IngestSettings.ToggleFavoriteDirectory(t83Set.FavoriteRenamerDirs, @"E:\Archive\NEV", IngestSettings.MaxFavoriteTargetDirs, out t83FavNow);
                Assert(t83FavNow && t83Set.FavoriteRenamerDirs.Count == 1, "ToggleFavoriteDirectory must pin renamer folder");
                SettingsStore.SaveToFile(t83Set, t83SettingsPath);

                IngestSettings t83Reloaded = SettingsStore.LoadFromFile(t83SettingsPath);
                Assert(t83Reloaded.RecentRenamerDirs != null && t83Reloaded.RecentRenamerDirs.Count == 2
                    && string.Equals(t83Reloaded.RecentRenamerDirs[0], @"D:\Footage\ClipA", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t83Reloaded.RecentRenamerDirs[1], @"D:\Footage\ClipB", StringComparison.OrdinalIgnoreCase),
                    "RecentRenamerDirs must deduplicate, preserve MRU order, and roundtrip JSON cleanly");
                Assert(t83Reloaded.FavoriteRenamerDirs != null && t83Reloaded.FavoriteRenamerDirs.Count == 1
                    && string.Equals(t83Reloaded.FavoriteRenamerDirs[0], @"E:\Archive\NEV", StringComparison.OrdinalIgnoreCase),
                    "FavoriteRenamerDirs must roundtrip JSON cleanly");

                RenameItem t83Item = new RenameItem { SrcName = "CLIP_001.NEV", DstName = "CLIP_001.R3D" };
                Assert(t83Item.ExtBadge == "NEV" && !t83Item.HasThumbnail, "RenameItem ExtBadge/HasThumbnail initial state mismatch");
                List<string> t83Props = new List<string>();
                t83Item.PropertyChanged += delegate(object s, System.ComponentModel.PropertyChangedEventArgs ev) { t83Props.Add(ev.PropertyName); };
                System.Windows.Media.Imaging.BitmapSource t83Bmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    2, 2, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8);
                t83Bmp.Freeze();
                t83Item.ThumbnailImage = t83Bmp;
                Assert(t83Item.HasThumbnail && t83Props.Contains("ThumbnailImage") && t83Props.Contains("HasThumbnail"),
                    "Setting RenameItem.ThumbnailImage must raise ThumbnailImage and HasThumbnail change notifications");

                // ---------------------------------------------------------
                // 84. Window Geometry Multi-Monitor Clamping, Minimized/Maximized Capture & Legacy JSON Compat
                // ---------------------------------------------------------
                Console.WriteLine("[84] Testing Window Geometry Multi-Monitor Clamping, RestoreBounds Capture & Legacy Settings JSON Compat...");
                List<ScreenWorkAreaRect> t84DualScreens = new List<ScreenWorkAreaRect>
                {
                    new ScreenWorkAreaRect(0, 0, 1920, 1040, true),
                    new ScreenWorkAreaRect(1920, 0, 1920, 1040, false)
                };
                List<ScreenWorkAreaRect> t84PrimaryOnly = new List<ScreenWorkAreaRect>
                {
                    new ScreenWorkAreaRect(0, 0, 1920, 1040, true)
                };

                // 84a. Valid bounds on online secondary monitor restore directly
                WindowBoundsState t84SecSaved = new WindowBoundsState { Left = 2120, Top = 100, Width = 1280, Height = 840, Maximized = false };
                ResolvedWindowBounds t84SecOnline = WindowGeometryHelper.ResolveRestoredBounds(t84SecSaved, 600, 520, t84DualScreens);
                Assert(t84SecOnline.UseManualLocation && !t84SecOnline.WasRepositionedToPrimary
                    && Math.Abs(t84SecOnline.Left - 2120) < 0.5 && Math.Abs(t84SecOnline.Top - 100) < 0.5
                    && Math.Abs(t84SecOnline.Width - 1280) < 0.5 && Math.Abs(t84SecOnline.Height - 840) < 0.5
                    && !t84SecOnline.Maximized,
                    "Online secondary monitor window bounds must restore cleanly in place");

                // 84b. Unplugged secondary monitor -> re-centers cleanly inside primary work area and preserves Maximized flag
                WindowBoundsState t84SecMax = new WindowBoundsState { Left = 2120, Top = 100, Width = 1280, Height = 840, Maximized = true };
                ResolvedWindowBounds t84Unplugged = WindowGeometryHelper.ResolveRestoredBounds(t84SecMax, 600, 520, t84PrimaryOnly);
                Assert(t84Unplugged.UseManualLocation && t84Unplugged.WasRepositionedToPrimary && t84Unplugged.Maximized
                    && t84Unplugged.Left >= 0 && t84Unplugged.Left + t84Unplugged.Width <= 1920
                    && t84Unplugged.Top >= 0 && t84Unplugged.Top + t84Unplugged.Height <= 1040
                    && Math.Abs(t84Unplugged.Left - 320) < 1.5 && Math.Abs(t84Unplugged.Top - 100) < 1.5,
                    "Off-screen unplugged secondary monitor bounds must re-center inside primary work area while preserving Maximized");

                // 84c. Oversized saved window clamps to screen work area; undersized raises to MinWidth/MinHeight
                ResolvedWindowBounds t84Oversized = WindowGeometryHelper.ResolveRestoredBounds(
                    new WindowBoundsState { Left = 50, Top = 40, Width = 2600, Height = 1500, Maximized = false },
                    600, 520, t84PrimaryOnly);
                Assert(t84Oversized.UseManualLocation && t84Oversized.Width <= 1920 && t84Oversized.Height <= 1040
                    && t84Oversized.Left >= 0 && t84Oversized.Top >= 0,
                    "Oversized window must clamp to target monitor work area");

                ResolvedWindowBounds t84Undersized = WindowGeometryHelper.ResolveRestoredBounds(
                    new WindowBoundsState { Left = 1750, Top = 900, Width = 300, Height = 200, Maximized = false },
                    600, 520, t84PrimaryOnly);
                Assert(t84Undersized.UseManualLocation && Math.Abs(t84Undersized.Width - 600) < 0.5
                    && Math.Abs(t84Undersized.Height - 520) < 0.5
                    && t84Undersized.Left + t84Undersized.Width <= 1920 && t84Undersized.Top + t84Undersized.Height <= 1040,
                    "Undersized / edge-overflowing window must raise to MinWidth/MinHeight and clamp inside screen bounds");

                // 84d. Minimized capture ignored; Maximized capture records RestoreBounds instead of full-screen dimensions
                WindowBoundsState t84Prev = new WindowBoundsState { Left = 120, Top = 80, Width = 1280, Height = 840, Maximized = false };
                WindowBoundsState t84AfterMin = WindowGeometryHelper.CaptureBounds(
                    true, false, -32000, -32000, 160, 28, -32000, -32000, 160, 28, t84Prev);
                Assert(t84AfterMin != null && Math.Abs(t84AfterMin.Left - 120) < 0.5 && Math.Abs(t84AfterMin.Width - 1280) < 0.5 && !t84AfterMin.Maximized,
                    "Minimized window state must be ignored and keep previous normal bounds intact");

                WindowBoundsState t84AfterMax = WindowGeometryHelper.CaptureBounds(
                    false, true, 160, 90, 1340, 860, 0, 0, 1920, 1040, t84Prev);
                Assert(t84AfterMax != null && t84AfterMax.Maximized
                    && Math.Abs(t84AfterMax.Left - 160) < 0.5 && Math.Abs(t84AfterMax.Top - 90) < 0.5
                    && Math.Abs(t84AfterMax.Width - 1340) < 0.5 && Math.Abs(t84AfterMax.Height - 860) < 0.5,
                    "Maximized window capture must save normal RestoreBounds alongside Maximized=true");

                // 84e. Legacy settings JSON missing *WindowBounds deserializes as null; new bounds roundtrip cleanly
                string t84LegacyJsonPath = Path.Combine(testRoot, "t84_legacy_settings.json");
                File.WriteAllText(t84LegacyJsonPath, "{\"DarkTheme\":true,\"SettingsVersion\":3,\"TargetRootDir\":\"D:\\\\Footage\"}");
                IngestSettings t84LegacyLoaded = SettingsStore.LoadFromFile(t84LegacyJsonPath);
                Assert(t84LegacyLoaded != null && t84LegacyLoaded.MainWindowBounds == null
                    && t84LegacyLoaded.HistoryWindowBounds == null
                    && t84LegacyLoaded.RenamerWindowBounds == null
                    && t84LegacyLoaded.DetailWindowBounds == null,
                    "Legacy settings JSON without window geometry keys must deserialize bounds as null (fallback to centered defaults)");

                t84LegacyLoaded.MainWindowBounds = t84AfterMax;
                t84LegacyLoaded.HistoryWindowBounds = new WindowBoundsState { Left = 200, Top = 120, Width = 1020, Height = 680, Maximized = false };
                t84LegacyLoaded.RenamerWindowBounds = new WindowBoundsState { Left = 240, Top = 140, Width = 960, Height = 640, Maximized = false };
                t84LegacyLoaded.DetailWindowBounds = new WindowBoundsState { Left = 100, Top = 60, Width = 1180, Height = 780, Maximized = true };
                SettingsStore.SaveToFile(t84LegacyLoaded, t84LegacyJsonPath);
                IngestSettings t84Roundtrip = SettingsStore.LoadFromFile(t84LegacyJsonPath);
                Assert(t84Roundtrip.MainWindowBounds != null && t84Roundtrip.MainWindowBounds.Maximized
                    && Math.Abs(t84Roundtrip.MainWindowBounds.Width - 1340) < 0.5
                    && t84Roundtrip.HistoryWindowBounds != null && Math.Abs(t84Roundtrip.HistoryWindowBounds.Width - 1020) < 0.5
                    && t84Roundtrip.RenamerWindowBounds != null && Math.Abs(t84Roundtrip.RenamerWindowBounds.Width - 960) < 0.5
                    && t84Roundtrip.DetailWindowBounds != null && t84Roundtrip.DetailWindowBounds.Maximized,
                    "WindowBoundsState fields on IngestSettings must roundtrip JSON serialization losslessly");

                // ---------------------------------------------------------
                // 85. FileDetailMetadataSummary Dynamic Empty-Row Hiding & Video Detection
                // ---------------------------------------------------------
                Console.WriteLine("[85] Testing FileDetailMetadataSummary Empty-Row Hiding & Video Playability Rules...");
                MediaItem t85Sparse = new MediaItem
                {
                    FileName = "IMG_0001.JPG",
                    SourcePath = @"F:\DCIM\100TEST\IMG_0001.JPG",
                    Category = MediaCategories.JPG,
                    Subcategory = "Standalone",
                    SizeBytes = 4194304,
                    ModifiedUnixSeconds = 1796800000
                };
                FileDetailMetadataSummary t85SparseMeta = FileDetailMetadataSummary.Build(
                    t85Sparse, t85Sparse.SourcePath, @"D:\Archive\JPG\IMG_0001.JPG");
                Assert(!t85SparseMeta.ShowCameraLens && !t85SparseMeta.ShowExposureRating
                    && !t85SparseMeta.ShowCodecDuration && !t85SparseMeta.ShowGroup
                    && !t85SparseMeta.ShowVoiceMemo && !t85SparseMeta.ShowPairedRaw
                    && t85SparseMeta.ShowSourcePath && t85SparseMeta.ShowTargetPath && !t85SparseMeta.IsPlayableVideo
                    && string.IsNullOrEmpty(t85SparseMeta.CameraLensText) && string.IsNullOrEmpty(t85SparseMeta.GroupText),
                    "Sparse photo item must hide all empty optional metadata rows without placeholder strings");

                MediaItem t85Rich = new MediaItem
                {
                    FileName = "DSC_1024.NEF",
                    SourcePath = @"F:\DCIM\100NCZ_8\DSC_1024.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "PixelShift",
                    CameraModel = "NIKON Z 8",
                    LensModel = "NIKKOR Z 50mm f/1.2 S",
                    FocalLengthText = "50mm",
                    ApertureText = "f/1.4",
                    ShutterSpeedText = "1/500s",
                    IsoText = "ISO 100",
                    StarRating = 5,
                    IsProtected = true,
                    MediaWidth = 8256,
                    MediaHeight = 5504,
                    GroupId = "PS_001",
                    PairedVoicePath = @"F:\DCIM\100NCZ_8\DSC_1024.WAV",
                    PairedRawName = "DSC_1024.NEF",
                    SizeBytes = 52428800
                };
                FileDetailMetadataSummary t85RichMeta = FileDetailMetadataSummary.Build(
                    t85Rich, t85Rich.SourcePath, @"D:\Archive\NEF\DSC_1024.NEF");
                Assert(t85RichMeta.CategoryText == "NEF · 像素变化"
                    && t85RichMeta.ShowCameraLens && t85RichMeta.CameraLensText.Contains("NIKON Z 8") && t85RichMeta.CameraLensText.Contains("50mm f/1.2")
                    && t85RichMeta.ShowExposureRating && t85RichMeta.ExposureRatingLabel == "拍摄参数"
                    && t85RichMeta.ExposureRatingText.Contains("f/1.4") && t85RichMeta.ExposureRatingText.Contains("ISO 100")
                    && t85RichMeta.ShowCodecDuration && t85RichMeta.CodecDurationLabel == "画幅尺寸"
                    && t85RichMeta.CodecDurationText.Contains("8256×5504")
                    && t85RichMeta.ShowGroup && t85RichMeta.GroupLabel == "拍摄序列" && t85RichMeta.GroupText == "PS_001"
                    && t85RichMeta.ShowVoiceMemo && t85RichMeta.VoiceMemoText.EndsWith("DSC_1024.WAV", StringComparison.OrdinalIgnoreCase)
                    && t85RichMeta.ShowPairedRaw && t85RichMeta.PairedRawText == "DSC_1024.NEF"
                    && !t85RichMeta.IsPlayableVideo,
                    "Rich photo item must display every populated metadata row with accurate dynamic labels");

                MediaItem t85FlagOnly = new MediaItem
                {
                    FileName = "A001_C002.R3D",
                    SourcePath = @"F:\A001_C002.RDC\A001_C002_001.R3D",
                    Category = MediaCategories.R3D,
                    Subcategory = "RAW",
                    IsProtected = true,
                    PreserveRelDir = "A001_C002.RDC",
                    SizeBytes = 512
                };
                FileDetailMetadataSummary t85FlagMeta = FileDetailMetadataSummary.Build(t85FlagOnly, t85FlagOnly.SourcePath, "");
                Assert(t85FlagMeta.ExposureRatingLabel == "星标保护" && t85FlagMeta.ExposureRatingText == "已锁定"
                    && t85FlagMeta.GroupLabel == "RDC 卷夹" && t85FlagMeta.GroupText == "A001_C002.RDC"
                    && t85FlagMeta.FileSizeText == "512 字节",
                    "Flag-only & RDC items must switch dynamic labels cleanly without redundant prefixes");

                MediaItem t85Video = new MediaItem
                {
                    FileName = "CLIP_0008.NEV",
                    SourcePath = @"F:\DCIM\100NCZ_8\CLIP_0008.NEV",
                    Category = MediaCategories.NEV,
                    Subcategory = "Video",
                    VideoCodec = "N-RAW (8256×4644 · 59.94 fps)",
                    DurationSeconds = 14.5,
                    SizeBytes = 2147483648L
                };
                FileDetailMetadataSummary t85VideoMeta = FileDetailMetadataSummary.Build(t85Video, t85Video.SourcePath, "");
                Assert(t85VideoMeta.CategoryText == "NEV · 视频文件"
                    && t85VideoMeta.ShowCodecDuration && t85VideoMeta.CodecDurationLabel == "视频规格"
                    && t85VideoMeta.CodecDurationText.Contains("N-RAW") && t85VideoMeta.CodecDurationText.Contains("14.5s")
                    && t85VideoMeta.IsPlayableVideo && !t85VideoMeta.ShowTargetPath,
                    "Video item must expose codec/duration + 视频规格 label + IsPlayableVideo=true and hide empty target path row");

                // 85b. Preview source label suffix stripping & exact 3:2 canvas sizing math
                Assert(FileDetailMetadataSummary.FormatPreviewSourceLabel("NEF 高清嵌图 (SubIFD0) · 瞬切", "高清预览") == "NEF 高清嵌图",
                    "Must strip both (SubIFD0) and · 瞬切 suffixes from preview source label");
                Assert(FileDetailMetadataSummary.FormatPreviewSourceLabel("机内 1080p 预览 (NCVW)", "高清预览") == "机内 1080p 预览",
                    "Must strip (NCVW) technical suffix from preview source label");
                Assert(FileDetailMetadataSummary.FormatPreviewSourceLabel("高清预览（预加载命中）", "高清预览") == "高清预览",
                    "Must strip full-width parenthetical cache hint from preview source label");
                Assert(FileDetailMetadataSummary.FormatPreviewSourceLabel("", "高清预览") == "高清预览",
                    "Empty preview source label must return fallback");

                double t85Meta1080 = FileDetailMetadataSummary.ComputeSideBySideInspectorWidth(1892, 980);
                double t85PreviewRatio1080 = (1892 - 12 - t85Meta1080 - 2) / (980 - 2);
                Assert(Math.Abs(t85PreviewRatio1080 - 1.5) < 0.005,
                    string.Format("1920x1080 side-by-side preview ratio must match 3:2 (1.5), got {0:0.000}", t85PreviewRatio1080));

                double t85Meta125 = FileDetailMetadataSummary.ComputeSideBySideInspectorWidth(1508, 766);
                double t85PreviewRatio125 = (1508 - 12 - t85Meta125 - 2) / (766 - 2);
                Assert(Math.Abs(t85PreviewRatio125 - 1.5) < 0.005,
                    string.Format("1536x864 (125% DPI) side-by-side preview ratio must match 3:2 (1.5), got {0:0.000}", t85PreviewRatio125));

                // ---------------------------------------------------------
                // 86. Nested Parent/Child Source Folder Deduplication (CollapseNestedPaths & ScanMultiple)
                // ---------------------------------------------------------
                Console.WriteLine("[86] Testing Nested Parent/Child Source Folder Deduplication & ScanMultiple Zero-Duplicate Guard...");
                Assert(IngestSourceEntry.NormalizeSourceKey("E:") == @"E:\",
                    "Bare drive letter must normalize to E:\\ without inheriting CWD");
                Assert(IngestSourceEntry.IsSameOrSubPath(@"E:\DCIM", @"E:\DCIM\100NCZ_8"),
                    "Parent folder must cover direct subfolder");
                Assert(IngestSourceEntry.IsSameOrSubPath(@"E:", @"E:\DCIM\100NCZ_8"),
                    "Drive root must cover deeply nested subfolder");
                Assert(!IngestSourceEntry.IsSameOrSubPath(@"E:\DCIM", @"E:\DCIM2"),
                    "Sibling folder with shared string prefix (DCIM vs DCIM2) must NOT be treated as nested");

                // 86a. Subfolder first, then parent folder -> collapses to parent only
                List<string> t86DroppedA;
                List<string> t86CollapsedA = IngestSourceEntry.CollapseNestedPaths(
                    new List<string> { @"E:\DCIM\100NCZ_8", @"E:\DCIM" }, out t86DroppedA);
                Assert(t86CollapsedA.Count == 1 && string.Equals(t86CollapsedA[0], @"E:\DCIM", StringComparison.OrdinalIgnoreCase)
                    && t86DroppedA.Count == 1 && string.Equals(t86DroppedA[0], @"E:\DCIM\100NCZ_8", StringComparison.OrdinalIgnoreCase),
                    "Importing subfolder then parent folder must collapse to parent folder only");

                // 86b. Parent first, then subfolder -> collapses to parent only
                List<string> t86DroppedB;
                List<string> t86CollapsedB = IngestSourceEntry.CollapseNestedPaths(
                    new List<string> { @"E:\DCIM", @"E:\DCIM\100NCZ_8" }, out t86DroppedB);
                Assert(t86CollapsedB.Count == 1 && string.Equals(t86CollapsedB[0], @"E:\DCIM", StringComparison.OrdinalIgnoreCase)
                    && t86DroppedB.Count == 1,
                    "Importing parent folder then subfolder must collapse to parent folder only");

                // 86c. Multi-level nesting + unrelated sibling + prefix-trap sibling
                List<string> t86DroppedC;
                List<string> t86CollapsedC = IngestSourceEntry.CollapseNestedPaths(
                    new List<string> { @"E:\DCIM\100NCZ_8\Deep", @"E:\DCIM2", @"E:\DCIM\100NCZ_8", @"E:\DCIM" }, out t86DroppedC);
                Assert(t86CollapsedC.Count == 2 && t86DroppedC.Count == 2
                    && string.Equals(t86CollapsedC[0], @"E:\DCIM2", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t86CollapsedC[1], @"E:\DCIM", StringComparison.OrdinalIgnoreCase),
                    "Nested collapse must preserve sibling DCIM2 and drop both child and grandchild under DCIM");

                // 86d. BuildEntries & real-disk MediaScanner.ScanMultiple never produce duplicate files
                string t86ParentDir = Path.Combine(testRoot, "t86_shoot");
                string t86SubDir = Path.Combine(t86ParentDir, "100NCZ_8");
                Directory.CreateDirectory(t86SubDir);
                File.WriteAllBytes(Path.Combine(t86SubDir, "DSC_0001.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
                File.WriteAllBytes(Path.Combine(t86SubDir, "DSC_0002.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9, 0x01 });
                File.WriteAllBytes(Path.Combine(t86ParentDir, "DSC_0003.JPG"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9, 0x02, 0x03 });

                List<IngestSourceEntry> t86Built = IngestSourceEntry.BuildEntries(new List<string> { t86SubDir, t86ParentDir }, null);
                Assert(t86Built.Count == 1 && string.Equals(t86Built[0].RootPath, IngestSourceEntry.NormalizeSourceKey(t86ParentDir), StringComparison.OrdinalIgnoreCase),
                    "BuildEntries must automatically collapse child+parent into a single parent entry");

                // Manually construct overlapping entries to verify ScanMultiple defense-in-depth directly
                List<IngestSourceEntry> t86OverlapEntries = new List<IngestSourceEntry>
                {
                    new IngestSourceEntry { RootPath = t86SubDir, DisplayLabel = "100NCZ_8", CardFolderName = "100NCZ_8" },
                    new IngestSourceEntry { RootPath = t86ParentDir, DisplayLabel = "t86_shoot", CardFolderName = "t86_shoot" }
                };
                MultiScanResult t86Scan = MediaScanner.ScanMultiple(t86OverlapEntries, new IngestRules(), CancellationToken.None, null);
                Assert(t86Scan.Sources.Count == 1
                    && t86Scan.Merged.Items.Count == 3
                    && t86Scan.Merged.Stats[MediaCategories.JPG].Count == 3,
                    string.Format("ScanMultiple with overlapping subfolder+parent must yield exactly 1 source and 3 unique files, got {0} sources / {1} items",
                        t86Scan.Sources.Count, t86Scan.Merged.Items.Count));

                // ---------------------------------------------------------
                // 87. Post-Archive Manifest Auditor (MHL/TXT/CSV Parsing, Bitrot/Missing/Size Detection, Security & Report Export)
                // ---------------------------------------------------------
                Console.WriteLine("[87] Testing Post-Archive Manifest Auditor (MHL/TXT/CSV, Bitrot/Missing/Size, Path-Traversal & Report Export)...");
                string t87Src = Path.Combine(testRoot, "t87_src");
                string t87Pri = Path.Combine(testRoot, "t87_primary");
                string t87Sec = Path.Combine(testRoot, "t87_secondary");
                Directory.CreateDirectory(t87Src);
                Directory.CreateDirectory(t87Pri);
                Directory.CreateDirectory(t87Sec);

                byte[] t87Data1 = new byte[128 * 1024];
                byte[] t87Data2 = new byte[64 * 1024];
                byte[] t87Data3 = new byte[32 * 1024];
                byte[] t87Data4 = new byte[16 * 1024];
                for (int bi = 0; bi < t87Data1.Length; bi++) t87Data1[bi] = (byte)((bi * 13 + 7) & 0xFF);
                for (int bi = 0; bi < t87Data2.Length; bi++) t87Data2[bi] = (byte)((bi * 29 + 3) & 0xFF);
                for (int bi = 0; bi < t87Data3.Length; bi++) t87Data3[bi] = (byte)((bi * 41 + 11) & 0xFF);
                for (int bi = 0; bi < t87Data4.Length; bi++) t87Data4[bi] = (byte)((bi * 53 + 19) & 0xFF);

                string t87F1 = Path.Combine(t87Src, "A001.NEF");
                string t87F2 = Path.Combine(t87Src, "A002.NEF");
                string t87F3 = Path.Combine(t87Src, "A003.JPG");
                string t87F4 = Path.Combine(t87Src, "A004.JPG");
                File.WriteAllBytes(t87F1, t87Data1);
                File.WriteAllBytes(t87F2, t87Data2);
                File.WriteAllBytes(t87F3, t87Data3);
                File.WriteAllBytes(t87F4, t87Data4);

                List<MediaItem> t87Items = new List<MediaItem>
                {
                    new MediaItem { SourcePath = t87F1, FileName = "A001.NEF", SizeBytes = t87Data1.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = t87F2, FileName = "A002.NEF", SizeBytes = t87Data2.Length, Category = MediaCategories.NEF },
                    new MediaItem { SourcePath = t87F3, FileName = "A003.JPG", SizeBytes = t87Data3.Length, Category = MediaCategories.JPG },
                    new MediaItem { SourcePath = t87F4, FileName = "A004.JPG", SizeBytes = t87Data4.Length, Category = MediaCategories.JPG }
                };

                CopyExecutionResult t87Copy = new SafeCopier().Execute(
                    t87Items, t87Pri, t87Sec, "copy", "strict", true, new IngestRules(), CancellationToken.None, null, null);
                Assert(t87Copy.Succeeded && t87Copy.SuccessCount == 4 && File.Exists(t87Copy.ReportPath) && File.Exists(t87Copy.MhlReportPath),
                    "SafeCopier dual-disk strict batch must succeed and emit TXT/CSV/MHL manifests");

                // 87a. ResolveBestManifestPath prefers sibling .mhl and also discovers manifest when recordedReportPath is empty
                string t87ResolvedFromTxt = ManifestAuditor.ResolveBestManifestPath(t87Pri, t87Copy.ReportPath);
                string t87AutoDiscovered = ManifestAuditor.ResolveBestManifestPath(t87Pri, "");
                Assert(string.Equals(t87ResolvedFromTxt, t87Copy.MhlReportPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t87AutoDiscovered, t87Copy.MhlReportPath, StringComparison.OrdinalIgnoreCase),
                    "ResolveBestManifestPath must prefer sibling .mhl and auto-discover .mhl when ReportPath is blank");

                // 87a-fallback: Corrupt/truncated .mhl must fall back to healthy sibling .txt automatically
                string t87CorruptMhlDir = Path.Combine(testRoot, "t87_corrupt_mhl");
                Directory.CreateDirectory(t87CorruptMhlDir);
                string t87FbTxt = Path.Combine(t87CorruptMhlDir, Path.GetFileName(t87Copy.ReportPath));
                string t87FbMhl = Path.ChangeExtension(t87FbTxt, ".mhl");
                File.Copy(t87Copy.ReportPath, t87FbTxt);
                File.WriteAllText(t87FbMhl, "<?xml version=\"1.0\"?><hashlist><hash><file>TRUNCATED_CORRUPT_MHL_PAYLOAD_OVER_32_BYTES");
                Assert(string.Equals(ManifestAuditor.ResolveBestManifestPath(t87CorruptMhlDir, t87FbTxt), t87FbTxt, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ManifestAuditor.ResolveBestManifestPath(t87CorruptMhlDir, ""), t87FbTxt, StringComparison.OrdinalIgnoreCase),
                    "ResolveBestManifestPath must fall back to healthy .txt when .mhl is truncated/unparseable");

                // 87b. Healthy audit passes 100% across MHL, TXT (5-col dual-disk), CSV, and Secondary disk!
                ManifestParseResult t87ParseMhl = ManifestAuditor.ParseManifest(t87Copy.MhlReportPath, t87Pri, false);
                ManifestAuditResult t87HealthyMhl = ManifestAuditor.ExecuteAudit(t87Pri, t87ParseMhl, CancellationToken.None, null);
                Assert(t87HealthyMhl.AllPassed && t87HealthyMhl.PassedCount == 4 && t87HealthyMhl.AnomalyCount == 0,
                    "Healthy MHL audit must pass all 4 files with zero anomalies");

                ManifestParseResult t87ParseTxt = ManifestAuditor.ParseManifest(t87Copy.ReportPath, t87Pri, false);
                ManifestAuditResult t87HealthyTxt = ManifestAuditor.ExecuteAudit(t87Pri, t87ParseTxt, CancellationToken.None, null);
                Assert(t87HealthyTxt.AllPassed && t87HealthyTxt.PassedCount == 4,
                    "Healthy 5-column TXT manifest audit must pass all 4 files");

                string t87CsvPath = Path.ChangeExtension(t87Copy.ReportPath, ".csv");
                ManifestParseResult t87ParseCsv = ManifestAuditor.ParseManifest(t87CsvPath, t87Pri, false);
                ManifestAuditResult t87HealthyCsv = ManifestAuditor.ExecuteAudit(t87Pri, t87ParseCsv, CancellationToken.None, null);
                Assert(t87HealthyCsv.AllPassed && t87HealthyCsv.PassedCount == 4,
                    "Healthy CSV manifest audit must pass all 4 files");

                string t87SecManifest = ManifestAuditor.ResolveBestManifestPath(t87Sec, t87Copy.SecondaryReportPath);
                ManifestParseResult t87ParseSec = ManifestAuditor.ParseManifest(t87SecManifest, t87Sec, true);
                ManifestAuditResult t87HealthySec = ManifestAuditor.ExecuteAudit(t87Sec, t87ParseSec, CancellationToken.None, null);
                Assert(t87HealthySec.AllPassed && t87HealthySec.PassedCount == 4,
                    "Healthy secondary-disk manifest audit must pass all 4 files");

                // 87c. Simulate silent bitrot (1-byte flip), truncation (SizeMismatch), and deletion (Missing)
                string t87Archived1 = Path.Combine(t87Pri, "NEF", "A001.NEF");
                string t87Archived2 = Path.Combine(t87Pri, "NEF", "A002.NEF");
                string t87Archived3 = Path.Combine(t87Pri, "JPG", "A003.JPG");
                byte[] t87Bitrot = File.ReadAllBytes(t87Archived1);
                t87Bitrot[t87Bitrot.Length / 2] ^= 0x01;
                File.WriteAllBytes(t87Archived1, t87Bitrot);
                byte[] t87Trunc = new byte[t87Data2.Length - 10];
                Buffer.BlockCopy(t87Data2, 0, t87Trunc, 0, t87Trunc.Length);
                File.WriteAllBytes(t87Archived2, t87Trunc);
                File.Delete(t87Archived3);

                ManifestAuditResult t87Damaged = ManifestAuditor.ExecuteAudit(t87Pri, t87ParseMhl, CancellationToken.None, null);
                Assert(!t87Damaged.AllPassed && t87Damaged.PassedCount == 1
                    && t87Damaged.HashMismatchCount == 1 && t87Damaged.SizeMismatchCount == 1
                    && t87Damaged.MissingCount == 1 && t87Damaged.AnomalyCount == 3,
                    string.Format("Damaged audit expected 1 pass / 1 bitrot / 1 size / 1 missing, got {0}/{1}/{2}/{3}",
                        t87Damaged.PassedCount, t87Damaged.HashMismatchCount, t87Damaged.SizeMismatchCount, t87Damaged.MissingCount));

                // 87d. Path traversal & rooted path defense + report export + DeletedOrEmpty artifact ignore
                string t87SafeOut;
                Assert(!ManifestAuditor.TryResolveSafeFilePath(t87Pri, @"..\..\Windows\win.ini", out t87SafeOut)
                    && !ManifestAuditor.TryResolveSafeFilePath(t87Pri, @"C:\Windows\win.ini", out t87SafeOut)
                    && ManifestAuditor.TryResolveSafeFilePath(t87Pri, @"NEF\A001.NEF", out t87SafeOut),
                    "TryResolveSafeFilePath must block directory traversal and rooted paths while allowing in-root paths");

                string t87XxeMhl = Path.Combine(t87Pri, "malicious_xxe.mhl");
                File.WriteAllText(t87XxeMhl, "<?xml version=\"1.0\"?><!DOCTYPE foo [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]><hashlist><hash><file>&xxe;</file><size>1</size><sha256>" + new string('a', 64) + "</sha256></hash></hashlist>");
                bool t87XxeBlocked = false;
                try { ManifestAuditor.ParseManifest(t87XxeMhl, t87Pri, false); }
                catch (System.Xml.XmlException) { t87XxeBlocked = true; }
                Assert(t87XxeBlocked, "MHL XML parser must prohibit DTD/XXE payloads via DtdProcessing.Prohibit");

                string t87ReportOut = ManifestAuditor.WriteAuditReport(t87Damaged, null);
                Assert(File.Exists(t87ReportOut) && File.ReadAllText(t87ReportOut, Encoding.UTF8).Contains("CORRUPTED")
                    && File.ReadAllText(t87ReportOut, Encoding.UTF8).Contains("MISSING"),
                    "WriteAuditReport must emit readable UTF-8 report detailing corrupted and missing files");

                string t87ReportOnlyDir = Path.Combine(testRoot, "t87_report_only");
                Directory.CreateDirectory(t87ReportOnlyDir);
                File.Copy(t87ReportOut, Path.Combine(t87ReportOnlyDir, Path.GetFileName(t87ReportOut)));
                Assert(IngestHistoryStore.EvaluateTargetPathAvailability(t87ReportOnlyDir) == ArchiveTargetAvailability.DeletedOrEmpty,
                    "Archive folder containing only Pudding_体检报告_*.txt must still evaluate as DeletedOrEmpty");

                // 87e. AuditPauseController pauses and resumes cleanly without corrupting hashes or inflating active elapsed time
                using (AuditPauseController t87Pause = new AuditPauseController())
                {
                    t87Pause.Pause();
                    Assert(t87Pause.IsPaused, "AuditPauseController must enter paused state immediately");
                    System.Threading.Tasks.Task<ManifestAuditResult> t87PausedTask = System.Threading.Tasks.Task.Run(delegate
                    {
                        return ManifestAuditor.ExecuteAudit(t87Sec, t87ParseSec, CancellationToken.None, t87Pause, null);
                    });
                    Assert(!t87PausedTask.Wait(180), "Paused audit must remain suspended until Resume() is called");
                    t87Pause.Resume();
                    Assert(!t87Pause.IsPaused && t87PausedTask.Wait(10000), "Resumed audit must complete promptly");
                    ManifestAuditResult t87ResumedRes = t87PausedTask.Result;
                    Assert(t87ResumedRes.AllPassed && t87ResumedRes.PassedCount == 4,
                        "Resumed audit after pause must verify all 4 files cleanly with zero hash errors");
                }

                Console.WriteLine("[88] Testing WCAG AA Theme Contrast Tokens (Muted, Danger, Star, Segmented InfoFg & Footer 0.84)...");
                double dangerCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.DangerButtonBgHex, "#FFFFFFFF");
                double dangerHoverCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.DangerButtonHoverHex, "#FFFFFFFF");
                double dangerPressedCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.DangerButtonPressedHex, "#FFFFFFFF");
                Assert(dangerCr >= 5.0, "Danger button white text contrast must be >= 5.0:1 (got " + dangerCr.ToString("0.00") + ")");
                Assert(dangerHoverCr >= 4.5, "Danger button hover white text contrast must be >= 4.5:1 (got " + dangerHoverCr.ToString("0.00") + ")");
                Assert(dangerPressedCr >= 6.0, "Danger button pressed white text contrast must be >= 6.0:1 (got " + dangerPressedCr.ToString("0.00") + ")");
                double successBtnCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.SuccessButtonBgHex, "#FFFFFFFF");
                double successHoverCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.SuccessButtonHoverHex, "#FFFFFFFF");
                double successPressedCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.SuccessButtonPressedHex, "#FFFFFFFF");
                Assert(successBtnCr >= 5.0, "Success completed button white text contrast must be >= 5.0:1 (got " + successBtnCr.ToString("0.00") + ")");
                Assert(successHoverCr >= 6.0, "Success completed button hover contrast must be >= 6.0:1 (got " + successHoverCr.ToString("0.00") + ")");
                Assert(successPressedCr >= 8.0, "Success completed button pressed contrast must be >= 8.0:1 (got " + successPressedCr.ToString("0.00") + ")");

                List<AccentPaletteInfo> allAccentChecks = new List<AccentPaletteInfo>(ThemeCatalog.Palettes);
                allAccentChecks.Add(ThemeCatalog.ResolveAccentPalette("custom", "#FFFFE000"));
                allAccentChecks.Add(ThemeCatalog.ResolveAccentPalette("custom", "#FF00FFFF"));
                allAccentChecks.Add(ThemeCatalog.ResolveAccentPalette("custom", "#FF0A1240"));

                foreach (BackgroundPaletteInfo bgInfo in ThemeCatalog.Backgrounds)
                {
                    ResolvedSurfacePalette darkSurf = ThemeCatalog.ResolveSurfacePalette(true, bgInfo.Id, null, false);
                    double darkMutedCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.DarkTextMutedHex, darkSurf.CardBgHex);
                    double darkStarCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.DarkStarBadgeFgHex, darkSurf.CardBgHex);
                    string darkFooterSec = ThemeCatalog.BlendHex(darkSurf.SurfaceLayerHex, ThemeCatalog.DarkTextSecondaryHex, 0.84);
                    double darkFooterCr = ThemeCatalog.GetContrastRatio(darkFooterSec, darkSurf.SurfaceLayerHex);
                    Assert(darkMutedCr >= 5.0,
                        "Dark TextMuted contrast on " + bgInfo.Id + " card must be >= 5.0:1 (got " + darkMutedCr.ToString("0.00") + ")");
                    Assert(darkStarCr >= 7.0,
                        "Dark StarBadge contrast on " + bgInfo.Id + " card must be >= 7.0:1 (got " + darkStarCr.ToString("0.00") + ")");
                    Assert(darkFooterCr >= 4.5,
                        "Dark unselected footer TextSecondary@0.84 on " + bgInfo.Id + " must be >= 4.5:1 (got " + darkFooterCr.ToString("0.00") + ")");

                    ResolvedSurfacePalette lightSurf = ThemeCatalog.ResolveSurfacePalette(false, bgInfo.Id, null, false);
                    double lightMutedCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.LightTextMutedHex, lightSurf.CardBgHex);
                    double lightStarCr = ThemeCatalog.GetContrastRatio(ThemeCatalog.LightStarBadgeFgHex, lightSurf.CardBgHex);
                    string lightFooterSec = ThemeCatalog.BlendHex(lightSurf.SurfaceLayerHex, ThemeCatalog.LightTextSecondaryHex, 0.84);
                    double lightFooterCr = ThemeCatalog.GetContrastRatio(lightFooterSec, lightSurf.SurfaceLayerHex);
                    Assert(lightMutedCr >= 4.5,
                        "Light TextMuted contrast on " + bgInfo.Id + " card must be >= 4.5:1 (got " + lightMutedCr.ToString("0.00") + ")");
                    Assert(lightStarCr >= 4.5,
                        "Light StarBadge contrast on " + bgInfo.Id + " card must be >= 4.5:1 (got " + lightStarCr.ToString("0.00") + ")");
                    Assert(lightFooterCr >= 4.5,
                        "Light unselected footer TextSecondary@0.84 on " + bgInfo.Id + " must be >= 4.5:1 (got " + lightFooterCr.ToString("0.00") + ")");

                    foreach (AccentPaletteInfo acc in allAccentChecks)
                    {
                        double darkSegCr = ThemeCatalog.GetContrastRatio(acc.DarkInfoFgHex, darkSurf.CardBgHex);
                        double lightSegCr = ThemeCatalog.GetContrastRatio(acc.LightInfoFgHex, lightSurf.CardBgHex);
                        Assert(darkSegCr >= 4.5,
                            "Dark InfoFg (" + acc.Name + ") on " + bgInfo.Id + " card must be >= 4.5:1 (got " + darkSegCr.ToString("0.00") + ")");
                        Assert(lightSegCr >= 4.5,
                            "Light InfoFg (" + acc.Name + ") on " + bgInfo.Id + " card must be >= 4.5:1 (got " + lightSegCr.ToString("0.00") + ")");
                    }
                }

                Console.WriteLine("[89] Testing Responsive Layout Monotonicity (900..2560px) & Stacked Inspector MaxHeight Bounds...");
                double prevLeftW = ResponsiveLayoutHelper.ComputeSideBySideLeftWidth(900.0);
                double prevRightW = (900.0 - 28.0) - prevLeftW - ResponsiveLayoutHelper.SideBySideSpacerWidth;
                Assert(prevLeftW == ResponsiveLayoutHelper.MinSideBySideLeftWidth,
                    "At 900px, side-by-side left width must start at MinSideBySideLeftWidth");
                for (int w = 901; w <= 2560; w++)
                {
                    double curLeftW = ResponsiveLayoutHelper.ComputeSideBySideLeftWidth((double)w);
                    double curRightW = ((double)w - 28.0) - curLeftW - ResponsiveLayoutHelper.SideBySideSpacerWidth;
                    Assert(curLeftW >= prevLeftW,
                        "Left column width must be non-decreasing at width=" + w);
                    Assert(curRightW >= prevRightW,
                        "Right inspector column width must never shrink when widening window (shrunk at width=" + w + ": " + prevRightW + " -> " + curRightW + ")");
                    prevLeftW = curLeftW;
                    prevRightW = curRightW;
                }
                Assert(ResponsiveLayoutHelper.ComputeSideBySideLeftWidth(1120.0) == ResponsiveLayoutHelper.MaxSideBySideLeftWidth,
                    "At 1120px, side-by-side left width must reach MaxSideBySideLeftWidth");
                double mh520 = ResponsiveLayoutHelper.ComputeStackedInspectorMaxHeight(520.0);
                double mh700 = ResponsiveLayoutHelper.ComputeStackedInspectorMaxHeight(700.0);
                double mh840 = ResponsiveLayoutHelper.ComputeStackedInspectorMaxHeight(840.0);
                Assert(mh520 >= 260.0 && mh520 < 520.0 && mh700 > mh520 && mh840 > mh700 && !double.IsInfinity(mh840),
                    "Stacked InspectorCard MaxHeight must stay finite, bounded, and grow cleanly with window height");

                Console.WriteLine("[90] Testing History Save Failure Status, Atomic Manifests & .puddingbak Crash Recovery...");
                string t90Dir = Path.Combine(testRoot, "t90_reliability");
                Directory.CreateDirectory(t90Dir);
                string t90Hist = Path.Combine(t90Dir, "history.json");
                List<MediaItem> t90Items = new List<MediaItem>
                {
                    new MediaItem { FileName = "A001.NEF", SizeBytes = 1024, SourcePath = Path.Combine(t90Dir, "A001.NEF") }
                };
                string t90Err;
                Assert(IngestHistoryStore.RecordBatchArchiveToFile(t90Hist, t90Items, t90Dir, "", "copy", null, out t90Err),
                    "Initial history save must return true");
                Assert(string.IsNullOrEmpty(t90Err), "Successful history save must report empty error");
                using (FileStream histLock = new FileStream(t90Hist, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    string lockErr;
                    bool lockSaved = IngestHistoryStore.RecordBatchArchiveToFile(t90Hist, t90Items, t90Dir, "", "copy", null, out lockErr);
                    Assert(!lockSaved && !string.IsNullOrEmpty(lockErr),
                        "Locked history file must return false with explicit error message instead of silently swallowing failure");
                }
                Assert(IngestHistoryStore.LoadAllRecordsFromFile(t90Hist).Count == 1,
                    "Failed history save under file lock must preserve prior valid history records intact");

                // 90b. Orphaned .puddingbak crash recovery vs stale .puddingbak cleanup vs active locked .puddingbak
                string t90BakDir = Path.Combine(t90Dir, "bak_recovery");
                Directory.CreateDirectory(t90BakDir);
                string lostOrig = Path.Combine(t90BakDir, "DSC_0001.NEF");
                string lostBak = lostOrig + SafeCopier.TempBackupSuffix;
                File.WriteAllText(lostBak, "ORIGINAL_NEF_PAYLOAD");

                string intactOrig = Path.Combine(t90BakDir, "DSC_0002.NEF");
                string staleBak = intactOrig + SafeCopier.TempBackupSuffix;
                File.WriteAllText(intactOrig, "NEW_COMMITTED_PAYLOAD");
                File.WriteAllText(staleBak, "OLD_STALE_BACKUP");

                string lockedOrig = Path.Combine(t90BakDir, "DSC_0003.NEF");
                string lockedBak = lockedOrig + SafeCopier.TempBackupSuffix;
                File.WriteAllText(lockedBak, "ACTIVE_LOCKED_BACKUP");

                string roPart = Path.Combine(t90BakDir, "DSC_0004.NEF" + SafeCopier.TempPartSuffix);
                File.WriteAllText(roPart, "PARTIAL");
                File.SetAttributes(roPart, FileAttributes.ReadOnly);

                int recBaks, clnParts, clnStaleBaks;
                using (FileStream bakLock = new FileStream(lockedBak, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    SafeCopier.RecoverAndCleanupOrphanedTempFiles(t90BakDir, out recBaks, out clnParts, out clnStaleBaks);
                    Assert(File.Exists(lockedBak) && !File.Exists(lockedOrig),
                        "Active exclusively locked .puddingbak must never be touched during recovery");
                }
                Assert(recBaks == 1 && clnStaleBaks == 1 && clnParts == 1,
                    string.Format("Expected recovered=1, staleBak=1, parts=1 (got {0}/{1}/{2})", recBaks, clnStaleBaks, clnParts));
                Assert(File.Exists(lostOrig) && !File.Exists(lostBak) && File.ReadAllText(lostOrig) == "ORIGINAL_NEF_PAYLOAD",
                    "Missing target with orphaned .puddingbak must be restored intact");
                Assert(File.Exists(intactOrig) && !File.Exists(staleBak) && File.ReadAllText(intactOrig) == "NEW_COMMITTED_PAYLOAD",
                    "Stale .puddingbak with existing target must be removed without altering target");
                Assert(!File.Exists(roPart), "ReadOnly orphaned .puddingpart must be cleaned");

                // 90c. Atomic manifests leave zero leftover .tmp files and keep BOM / MHL integrity
                string t90Src = Path.Combine(t90Dir, "src");
                string t90Dst = Path.Combine(t90Dir, "dst");
                Directory.CreateDirectory(t90Src);
                string t90File = Path.Combine(t90Src, "M001.JPG");
                File.WriteAllBytes(t90File, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 });
                List<MediaItem> t90CopyList = new List<MediaItem>
                {
                    new MediaItem { FileName = "M001.JPG", SourcePath = t90File, SizeBytes = 8, Category = MediaCategories.JPG, Subcategory = "Standard", IsSelected = true }
                };
                CopyExecutionResult t90Res = copier.Execute(
                    t90CopyList, t90Dst, null, "copy", "strict", true,
                    new IngestRules(), CancellationToken.None, null, null);
                Assert(t90Res.Succeeded && !t90Res.ManifestWriteFailed && !t90Res.SecondaryManifestWriteFailed,
                    "Normal atomic manifest write must succeed with zero manifest failure flags");
                Assert(File.Exists(t90Res.ReportPath) && File.Exists(t90Res.CsvReportPath) && File.Exists(t90Res.MhlReportPath),
                    "Atomic .txt/.csv/.mhl manifests must all be present on disk");
                Assert(Directory.GetFiles(t90Dst, "*.tmp").Length == 0,
                    "Atomic manifest writes must leave zero leftover .tmp files");
                byte[] csvHead = File.ReadAllBytes(t90Res.CsvReportPath);
                Assert(csvHead.Length >= 3 && csvHead[0] == 0xEF && csvHead[1] == 0xBB && csvHead[2] == 0xBF,
                    "Atomic CSV manifest must preserve UTF-8 BOM for Excel compatibility");

                Console.WriteLine("[91] Testing Unified Preflight Disk-Space & Overwrite-Peak Assessment...");
                long gb = 1024L * 1024L * 1024L;
                List<MediaItem> t91TenGb = new List<MediaItem>();
                for (int i = 0; i < 10; i++)
                {
                    t91TenGb.Add(new MediaItem { FileName = string.Format("CLIP_{0:00}.NEF", i), SizeBytes = 1L * gb });
                }

                // 91a. Brand-new target dir with 5 GB free for 10 GB batch -> Blocking
                PreflightCheckReport pf91NewShort = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\NewShoot", "", false, t91TenGb, "NTFS", null,
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, 5L * gb, null, false, null);
                Assert(pf91NewShort.HasBlockingError && pf91NewShort.HasBlockingSpaceError && pf91NewShort.PrimarySpaceIssue != null && pf91NewShort.PrimarySpaceIssue.IsBlocking,
                    "Brand-new target dir with insufficient space must be Hard-Blocked in preflight");
                Assert(!string.IsNullOrEmpty(pf91NewShort.BuildShortStartHint()) && !string.IsNullOrEmpty(pf91NewShort.BuildDetailedBlockingDialogMessage()),
                    "Blocking space error must populate start tooltip & detailed dialog message");

                // 91b. Existing target dir + SkipIdentical + 5 GB free (largest file 1 GB) -> Warning (incremental skip may fit)
                PreflightCheckReport pf91SkipWarn = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\ExistingShoot", "", false, t91TenGb, "NTFS", null,
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, 5L * gb, null, true, null);
                Assert(!pf91SkipWarn.HasBlockingError && pf91SkipWarn.HasSpaceWarning
                    && pf91SkipWarn.PrimarySpaceIssue != null && pf91SkipWarn.PrimarySpaceIssue.CanMaybeFitViaIncrementalSkip,
                    "Existing dir under SkipIdentical with space >= largest file must warn (not hard-block) so incremental skip remains possible");
                Assert(!string.IsNullOrEmpty(pf91SkipWarn.BuildSpaceConfirmationMessage()),
                    "Confirmable space warning must build a non-empty confirmation dialog message");

                // 91c. Existing target dir + SkipIdentical, but largest single file (6 GB) exceeds 5 GB free -> Blocking
                List<MediaItem> t91HugeOne = new List<MediaItem>
                {
                    new MediaItem { FileName = "HUGE.NEV", SizeBytes = 6L * gb }
                };
                PreflightCheckReport pf91HugeBlock = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\ExistingShoot", "", false, t91HugeOne, "NTFS", null,
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, 5L * gb, null, true, null);
                Assert(pf91HugeBlock.HasBlockingError && pf91HugeBlock.HasBlockingSpaceError,
                    "Even existing target dir under SkipIdentical must hard-block when free space cannot hold the largest single file");

                // 91d. OverwriteVerified on existing dir accounts for transient overwrite peak + fixed reserve (10.2 GB < 10 GB + 512 MB + 64 MB -> Blocking!)
                long tenPointTwoGb = (10L * gb) + (200L * 1024L * 1024L);
                PreflightCheckReport pf91OverwriteBlock = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\ExistingShoot", "", false, t91TenGb, "NTFS", null,
                    DuplicateFilePolicy.OverwriteVerified, tenPointTwoGb, null, true, null);
                Assert(pf91OverwriteBlock.HasBlockingError && pf91OverwriteBlock.PrimarySpaceIssue != null
                    && pf91OverwriteBlock.PrimarySpaceIssue.OverwritePeakExtraBytes == IngestPreflightValidator.MaxOverwriteTransientPeakBytes
                    && pf91OverwriteBlock.PrimarySpaceIssue.PeakRequiredBytes > tenPointTwoGb,
                    "OverwriteVerified on existing dir must include transient overwrite peak + fixed reserve and block when free space is too tight");

                // Same 10.2 GB under SkipIdentical -> fits peak (10 GB + 64 MB) with < 5 GB remaining -> LowHeadroom Warning
                PreflightCheckReport pf91LowHeadroom = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\ExistingShoot", "", false, t91TenGb, "NTFS", null,
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, tenPointTwoGb, null, true, null);
                Assert(!pf91LowHeadroom.HasBlockingError && pf91LowHeadroom.HasSpaceWarning
                    && pf91LowHeadroom.PrimarySpaceIssue != null && pf91LowHeadroom.PrimarySpaceIssue.SpaceStatus == DiskSpaceStatus.LowHeadroom,
                    "Tight post-write remaining (< 5 GB) above peak requirement must raise a confirmable LowHeadroom warning");

                // 91e. Dual-disk sharing SAME volume (D:\Main + D:\Backup) doubles peak demand -> 15 GB free for 10 GB batch must Block
                PreflightCheckReport pf91SameVol = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\Main", @"D:\Backup", true, t91TenGb, "NTFS", "NTFS",
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, 15L * gb, 15L * gb, true, true);
                Assert(pf91SameVol.PrimarySecondarySameVolume && pf91SameVol.HasBlockingError && pf91SameVol.HasBlockingSpaceError
                    && pf91SameVol.PrimarySpaceIssue != null && pf91SameVol.PrimarySpaceIssue.SharesVolumeWithPeer
                    && pf91SameVol.PrimarySpaceIssue.PeakRequiredBytes > 20L * gb,
                    "Dual-disk mirroring onto the same logical volume must compute 2x peak required space and block when free space < 2x");

                // 91f. Dual-disk on separate volumes: primary ample (100 GB), secondary short (4 GB) -> Secondary blocks & takes focus
                PreflightCheckReport pf91SecShort = IngestPreflightValidator.EvaluateMultiple(
                    new List<string> { @"C:\Card" }, @"D:\Main", @"E:\Backup", true, t91TenGb, "NTFS", "NTFS",
                    DuplicateFilePolicy.SkipIdenticalRenameConflict, 100L * gb, 4L * gb, false, false);
                Assert(pf91SecShort.HasBlockingError && pf91SecShort.PrimarySpaceIssue == null
                    && pf91SecShort.SecondarySpaceIssue != null && pf91SecShort.SecondarySpaceIssue.IsBlocking
                    && pf91SecShort.IsSecondaryPrimaryFocus,
                    "Separate-volume dual-disk must evaluate secondary space independently and direct fix focus to secondary disk");

                Console.WriteLine("[92] Testing 64 KB Dedup Fast-Reject Pre-Screen, Mid-File Corruption Safety & Source Hash Reuse...");
                string t92Dir = Path.Combine(testRoot, "t92_dedup_opt");
                string t92SrcDir = Path.Combine(t92Dir, "src");
                Directory.CreateDirectory(t92SrcDir);
                string t92SrcFile = Path.Combine(t92SrcDir, "CLIP92.NEF");
                byte[] t92Payload = new byte[256 * 1024];
                for (int bi = 0; bi < t92Payload.Length; bi++)
                    t92Payload[bi] = (byte)((bi * 31 + 17) & 0xFF);
                File.WriteAllBytes(t92SrcFile, t92Payload);
                List<MediaItem> t92Items = new List<MediaItem>
                {
                    new MediaItem
                    {
                        FileName = "CLIP92.NEF",
                        SourcePath = t92SrcFile,
                        SizeBytes = t92Payload.Length,
                        Category = MediaCategories.NEF,
                        Subcategory = "Standard",
                        IsSelected = true
                    }
                };
                IngestRules t92Rules = new IngestRules { DuplicatePolicy = DuplicateFilePolicy.SkipIdenticalRenameConflict };

                // 92a. Same-size >128 KB candidate with different head byte -> fast-rejected via 64 KB pre-screen & auto-renamed
                string t92DstA = Path.Combine(t92Dir, "dst_fast_reject");
                string t92NefA = Path.Combine(t92DstA, "NEF");
                Directory.CreateDirectory(t92NefA);
                byte[] diffHead = (byte[])t92Payload.Clone();
                diffHead[0] ^= 0xFF;
                File.WriteAllBytes(Path.Combine(t92NefA, "CLIP92.NEF"), diffHead);
                CopyExecutionResult t92ResA = copier.Execute(
                    t92Items, t92DstA, null, "copy", "strict", false,
                    t92Rules, CancellationToken.None, null, null);
                Assert(t92ResA.Succeeded && t92ResA.SuccessCount == 1 && t92ResA.SkippedCount == 0
                    && t92ResA.DedupQuickRejectedCount >= 1,
                    "Same-size >128 KB file with different header must trigger 64 KB fast-reject and write renamed copy");
                Assert(File.Exists(Path.Combine(t92NefA, "CLIP92_1.NEF")),
                    "Fast-rejected conflict must auto-rename new copy to CLIP92_1.NEF without overwriting existing file");

                // 92b. Mid-file corruption safety: identical 64 KB head + 64 KB tail, flipped middle byte -> MUST NOT false-skip!
                string t92DstB = Path.Combine(t92Dir, "dst_mid_corrupt");
                string t92NefB = Path.Combine(t92DstB, "NEF");
                Directory.CreateDirectory(t92NefB);
                byte[] midCorrupt = (byte[])t92Payload.Clone();
                midCorrupt[128 * 1024] ^= 0x5A;
                File.WriteAllBytes(Path.Combine(t92NefB, "CLIP92.NEF"), midCorrupt);
                CopyExecutionResult t92ResB = copier.Execute(
                    t92Items, t92DstB, null, "copy", "strict", false,
                    t92Rules, CancellationToken.None, null, null);
                Assert(t92ResB.Succeeded && t92ResB.SuccessCount == 1 && t92ResB.SkippedCount == 0
                    && t92ResB.DedupQuickRejectedCount == 0,
                    "Mid-file corruption with identical 64 KB head/tail must pass quick pre-screen and STILL be caught by mandatory full SHA-256");
                Assert(File.Exists(Path.Combine(t92NefB, "CLIP92_1.NEF")),
                    "Mid-file corrupted target must never be skipped; intact source must be written as CLIP92_1.NEF");

                // 92c. Dual-disk identical dedup: secondary must reuse source SHA-256 computed during primary dedup
                string t92DstPri = Path.Combine(t92Dir, "dst_dual_pri");
                string t92DstSec = Path.Combine(t92Dir, "dst_dual_sec");
                Directory.CreateDirectory(Path.Combine(t92DstPri, "NEF"));
                Directory.CreateDirectory(Path.Combine(t92DstSec, "NEF"));
                File.WriteAllBytes(Path.Combine(t92DstPri, "NEF", "CLIP92.NEF"), t92Payload);
                File.WriteAllBytes(Path.Combine(t92DstSec, "NEF", "CLIP92.NEF"), t92Payload);
                CopyExecutionResult t92ResC = copier.Execute(
                    t92Items, t92DstPri, t92DstSec, "copy", "strict", false,
                    t92Rules, CancellationToken.None, null, null);
                Assert(t92ResC.Succeeded && t92ResC.SkippedCount == 1 && t92ResC.SuccessCount == 0
                    && t92ResC.DedupSourceHashReusedCount >= 1,
                    "Dual-disk dedup must reuse primary source SHA-256 on secondary disk without re-reading source card");

                Console.WriteLine("[93] Testing Partial Manifest Failure Isolation, Verify-Time .puddingbak Recovery, Pre-Write Space Guard & Volume GUID Check...");
                string t93Dir = Path.Combine(testRoot, "t93_closing_pack");
                string t93SrcDir = Path.Combine(t93Dir, "src");
                Directory.CreateDirectory(t93SrcDir);
                string t93SmallSrc = Path.Combine(t93SrcDir, "SHOT93.JPG");
                byte[] t93SmallBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66 };
                File.WriteAllBytes(t93SmallSrc, t93SmallBytes);
                List<MediaItem> t93SmallItems = new List<MediaItem>
                {
                    new MediaItem
                    {
                        FileName = "SHOT93.JPG",
                        SourcePath = t93SmallSrc,
                        SizeBytes = t93SmallBytes.Length,
                        Category = MediaCategories.JPG,
                        Subcategory = "Standard",
                        IsSelected = true
                    }
                };

                // 93a. Partial manifest failure injection: fail .mhl while .txt and .csv succeed
                string t93Pri = Path.Combine(t93Dir, "pri_partial_manifest");
                string t93Sec = Path.Combine(t93Dir, "sec_partial_manifest");
                SafeCopier manifestFailCopier = new SafeCopier();
                manifestFailCopier.DiagnosticManifestWriteHook = delegate(string p)
                {
                    return p == null || !p.EndsWith(".mhl", StringComparison.OrdinalIgnoreCase);
                };
                CopyExecutionResult t93ManifestRes = manifestFailCopier.Execute(
                    t93SmallItems, t93Pri, t93Sec, "copy", "strict", true,
                    new IngestRules(), CancellationToken.None, null, null);
                Assert(t93ManifestRes.Succeeded,
                    "Partial manifest write failure must not mark verified copied media as failed");
                Assert(t93ManifestRes.ManifestWriteFailed && !string.IsNullOrEmpty(t93ManifestRes.ManifestWriteError)
                    && t93ManifestRes.ManifestWriteError.IndexOf("MHL", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Failed .mhl write must set ManifestWriteFailed and mention MHL in ManifestWriteError");
                Assert(t93ManifestRes.SecondaryManifestWriteFailed && !string.IsNullOrEmpty(t93ManifestRes.SecondaryManifestWriteError),
                    "Failed secondary .mhl write must set SecondaryManifestWriteFailed independently");
                Assert(!string.IsNullOrEmpty(t93ManifestRes.ReportPath) && File.Exists(t93ManifestRes.ReportPath)
                    && !string.IsNullOrEmpty(t93ManifestRes.CsvReportPath) && File.Exists(t93ManifestRes.CsvReportPath)
                    && string.IsNullOrEmpty(t93ManifestRes.MhlReportPath),
                    "Succeeded .txt and .csv manifest paths must be preserved even when sibling .mhl fails");
                Assert(!string.IsNullOrEmpty(t93ManifestRes.SecondaryReportPath) && File.Exists(t93ManifestRes.SecondaryReportPath),
                    "Succeeded secondary .txt manifest path must be preserved even when secondary .mhl fails");

                // 93b. TargetDirectoryVerifier.Verify auto-recovers orphaned .puddingbak before indexing
                string t93VerDst = Path.Combine(t93Dir, "verify_bak_recovery");
                string t93VerJpgDir = Path.Combine(t93VerDst, "JPG");
                Directory.CreateDirectory(t93VerJpgDir);
                string t93BakPath = Path.Combine(t93VerJpgDir, "SHOT93.JPG" + SafeCopier.TempBackupSuffix);
                string t93RestoredPath = Path.Combine(t93VerJpgDir, "SHOT93.JPG");
                File.WriteAllBytes(t93BakPath, t93SmallBytes);
                TargetVerifySummary t93VerSum = TargetDirectoryVerifier.Verify(
                    t93SmallItems, t93VerDst, new IngestRules(), TargetVerifyMode.DeepSha256, CancellationToken.None, null);
                Assert(t93VerSum.RecoveredBackupFilesCount == 1
                    && File.Exists(t93RestoredPath) && !File.Exists(t93BakPath)
                    && t93VerSum.MatchedCount == 1 && t93VerSum.MissingCount == 0,
                    "TargetDirectoryVerifier.Verify must recover orphaned .puddingbak before indexing and report intact file as Matched");

                // 93c. Per-file pre-write runtime space guard aborts cleanly before creating .puddingpart
                string t93BigSrc = Path.Combine(t93SrcDir, "BIG93.NEF");
                byte[] t93BigBytes = new byte[2 * 1024 * 1024];
                t93BigBytes[0] = 0x4D;
                t93BigBytes[t93BigBytes.Length - 1] = 0x2A;
                File.WriteAllBytes(t93BigSrc, t93BigBytes);
                List<MediaItem> t93BigItems = new List<MediaItem>
                {
                    new MediaItem
                    {
                        FileName = "BIG93.NEF",
                        SourcePath = t93BigSrc,
                        SizeBytes = t93BigBytes.Length,
                        Category = MediaCategories.NEF,
                        Subcategory = "Standard",
                        IsSelected = true
                    }
                };
                string t93TightDst = Path.Combine(t93Dir, "tight_prewrite_guard");
                SafeCopier preWriteSpaceCopier = new SafeCopier();
                preWriteSpaceCopier.DiagnosticPreWriteFreeBytesOverride = 1024L;
                CopyExecutionResult t93SpaceRes = preWriteSpaceCopier.Execute(
                    t93BigItems, t93TightDst, null, "copy", "strict", false,
                    new IngestRules(), CancellationToken.None, null, null);
                Assert(!t93SpaceRes.Succeeded && t93SpaceRes.ErrorCount == 1 && t93SpaceRes.SuccessCount == 0,
                    "Per-file pre-write space guard must fail cleanly when available space is smaller than the file");
                Assert(Directory.GetFiles(t93TightDst, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                    "Pre-write space guard rejection must leave zero leftover .puddingpart temp files");

                // 93d. Volume GUID same-volume detection
                string t93SubA = Path.Combine(t93Dir, "vol_a");
                string t93SubB = Path.Combine(t93Dir, "vol_b");
                Directory.CreateDirectory(t93SubA);
                Directory.CreateDirectory(t93SubB);
                Assert(IngestPreflightValidator.AreOnSameVolumeRoot(t93SubA, t93SubB),
                    "Two directories under the same real volume must be detected as same-volume via Volume GUID");
                Assert(!IngestPreflightValidator.AreOnSameVolumeRoot(@"C:\PuddingMain", @"Z:\PuddingBackup"),
                    "Paths on distinct drive volumes must not be falsely grouped as same-volume");

                Console.WriteLine("[94] Testing Footer Progress Percent & Average Speed Formatting...");
                Assert(FormatUtilities.FormatProgressPercent(0.0, false) == "0%", "0% running must format as 0%");
                Assert(FormatUtilities.FormatProgressPercent(-5.0, false) == "0%", "Negative pct must clamp to 0%");
                Assert(FormatUtilities.FormatProgressPercent(double.NaN, false) == "0%", "NaN pct must clamp to 0%");
                Assert(FormatUtilities.FormatProgressPercent(42.54, false) == "42.5%", "Running progress must format with 1 decimal");
                Assert(FormatUtilities.FormatProgressPercent(99.96, false) == "99.9%", "In-progress 99.96% must clamp to 99.9% before final commit");
                Assert(FormatUtilities.FormatProgressPercent(100.0, false) == "99.9%", "In-progress 100% must clamp to 99.9% until final state");
                Assert(FormatUtilities.FormatProgressPercent(99.96, true) == "100%", "Final completed 99.96% must format as clean 100%");
                Assert(FormatUtilities.FormatProgressPercent(100.0, true) == "100%", "Final completed 100% must format as clean 100%");
                Assert(FormatUtilities.FormatProgressPercent(63.4, true) == "63.4%", "Aborted/partial final pct must retain 1-decimal precision");
                Assert(FormatUtilities.FormatAverageSpeedLabel(0.0) == "均速 --", "Zero average speed must fall back to 均速 --");
                Assert(FormatUtilities.FormatAverageSpeedLabel(double.NaN) == "均速 --", "NaN average speed must fall back to 均速 --");
                Assert(FormatUtilities.FormatAverageSpeedLabel(512.5 * 1024.0 * 1024.0) == "均速 512.5 MB/s", "MB/s average speed must include 均速 prefix");
                Assert(FormatUtilities.FormatAverageSpeedLabel(1.15 * 1024.0 * 1024.0 * 1024.0) == "均速 1.15 GB/s", "GB/s average speed must include 均速 prefix");

                Console.WriteLine("[95] Testing Duplicate-Archive Guard Anti-Loop Precedence, File-Count Floor & Policy Bypass...");
                string t95Dir = Path.Combine(testRoot, "t95_dup_guard_loop");
                string t95Target = Path.Combine(t95Dir, "target");
                string t95Hist = Path.Combine(t95Dir, "history.json");
                Directory.CreateDirectory(Path.Combine(t95Target, "NEF"));
                List<MediaItem> t95Items = new List<MediaItem>();
                for (int k = 1; k <= 10; k++)
                {
                    t95Items.Add(new MediaItem
                    {
                        FileName = string.Format("Z8_{0:0000}.NEF", k),
                        Category = MediaCategories.NEF,
                        SizeBytes = 20000000 + k * 1000,
                        ModifiedUnixSeconds = 1797600000 + k * 10
                    });
                }
                DateTime t95Now = new DateTime(2026, 12, 19, 0, 10, 0, DateTimeKind.Utc);
                SessionArchiveSnapshot t95Snap = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t95Items, t95Target, "", t95Now.AddMinutes(-20), "copy", "strict", @"E:\DCIM", null);
                IngestHistoryStore.RecordBatchArchiveToFile(t95Hist, t95Items, t95Target, "", "copy");

                // 95a. Partially deleted target dir (only 2 of 10 files left) WITHOUT prior verify -> must NOT falsely prompt!
                File.WriteAllBytes(Path.Combine(t95Target, "NEF", "Z8_0001.NEF"), new byte[] { 1, 2 });
                File.WriteAllBytes(Path.Combine(t95Target, "NEF", "Z8_0002.NEF"), new byte[] { 3, 4 });
                DuplicateArchivePromptInfo p95PartialOnDisk = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(!p95PartialOnDisk.ShouldPrompt,
                    "Partially deleted target dir (2/10 files on disk) must NOT trigger false complete-archive prompt");

                // Restore all 10 files on disk to verify TargetVerifyState precedence & policy bypass
                for (int k = 3; k <= 10; k++)
                    File.WriteAllBytes(Path.Combine(t95Target, "NEF", string.Format("Z8_{0:0000}.NEF", k)), new byte[] { (byte)k });

                // 95b. Fresh TargetVerifyState says all selected items are Missing ("仅选未拷") -> MUST allow copy (no infinite loop!)
                List<MediaItem> t95MissingOnly = new List<MediaItem>();
                for (int k = 2; k < 10; k++)
                {
                    t95Items[k].TargetVerifyState = TargetVerifyState.Missing;
                    t95Items[k].IsTargetVerifyDeep = false;
                    t95MissingOnly.Add(t95Items[k]);
                }
                DuplicateArchivePromptInfo p95VerMissing = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95MissingOnly, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, t95Target, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(!p95VerMissing.ShouldPrompt,
                    "Selecting verified-Missing items for the verified target dir must NEVER re-trigger duplicate-archive verify loop");

                // 95c. Mixed verified selection: 2 Matched + 8 Missing (<80% matched) -> allow incremental copy
                t95Items[0].TargetVerifyState = TargetVerifyState.Matched;
                t95Items[1].TargetVerifyState = TargetVerifyState.Matched;
                DuplicateArchivePromptInfo p95VerLowMix = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, t95Target, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(!p95VerLowMix.ShouldPrompt,
                    "Verified mix with only 20% Matched and 80% Missing must proceed directly without verify loop");

                // 95d. Mixed verified selection: 8 Matched + 2 Missing (>=80% matched) -> prompt with SelectMissing guidance
                for (int k = 0; k < 8; k++)
                {
                    t95Items[k].TargetVerifyState = TargetVerifyState.Matched;
                    t95Items[k].IsTargetVerifyDeep = false;
                }
                t95Items[8].TargetVerifyState = TargetVerifyState.Missing;
                t95Items[9].TargetVerifyState = TargetVerifyState.Missing;
                DuplicateArchivePromptInfo p95VerHighMix = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, t95Target, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p95VerHighMix.ShouldPrompt && p95VerHighMix.AlreadyVerifiedCurrentTarget
                    && !p95VerHighMix.IsExactFullMatch && p95VerHighMix.MatchedSelectedCount == 8 && p95VerHighMix.VerifiedMissingCount == 2,
                    "Verified >=80% Matched mix must report accurate real-disk matched/missing counts and AlreadyVerifiedCurrentTarget=true");

                // 95e. 100% Matched after Quick verify vs Deep SHA-256 verify
                t95Items[8].TargetVerifyState = TargetVerifyState.Matched;
                t95Items[9].TargetVerifyState = TargetVerifyState.Matched;
                DuplicateArchivePromptInfo p95VerQuickAll = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, t95Target, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p95VerQuickAll.ShouldPrompt && p95VerQuickAll.AlreadyVerifiedCurrentTarget && p95VerQuickAll.IsExactFullMatch && !p95VerQuickAll.WasDeepVerified,
                    "100% Quick-verified match must set AlreadyVerifiedCurrentTarget=true and WasDeepVerified=false");

                for (int k = 0; k < 10; k++) t95Items[k].IsTargetVerifyDeep = true;
                DuplicateArchivePromptInfo p95VerDeepAll = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, t95Target, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p95VerDeepAll.ShouldPrompt && p95VerDeepAll.AlreadyVerifiedCurrentTarget && p95VerDeepAll.IsExactFullMatch && p95VerDeepAll.WasDeepVerified,
                    "100% Deep-verified match must set WasDeepVerified=true so dialog hides redundant verify button");

                // 95f. Explicit OverwriteVerified / AlwaysRename bypasses duplicate-archive prompt
                for (int k = 0; k < 10; k++) t95Items[k].ClearTargetVerifyState();
                Assert(!IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, null, DuplicateFilePolicy.OverwriteVerified).ShouldPrompt,
                    "OverwriteVerified policy must bypass history duplicate prompt");
                Assert(!IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t95Items, t95Target, "", false, false, t95Snap, t95Hist, t95Now, true, null, DuplicateFilePolicy.AlwaysRename).ShouldPrompt,
                    "AlwaysRename policy must bypass history duplicate prompt");

                Console.WriteLine("[96] Testing Green Completed Start Button State & Incremental Snapshot Merge...");
                string t96SrcKey = @"E:\DCIM";
                string t96Target = @"D:\Footage\20261219_Shoot";
                string t96Sec = @"F:\Backup\20261219_Shoot";
                List<MediaItem> t96FirstHalf = t95Items.Take(4).ToList();
                List<MediaItem> t96SecondHalf = t95Items.Skip(4).Take(6).ToList();

                // 96a. Strict Copy completed
                SessionArchiveSnapshot t96StrictCopy = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t96FirstHalf, t96Target, "", t95Now, "copy", "strict", t96SrcKey, null);
                StartButtonCompletedState s96Strict = IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(s96Strict.IsCompleted && s96Strict.ButtonLabel == "安全归档完成" && s96Strict.ToolTipText.IndexOf("安全模式", StringComparison.Ordinal) >= 0,
                    "Unchanged strict copy completion must display green '安全归档完成'");

                // 96b. Fast Copy / Strict Cut / Fast Cut labels
                SessionArchiveSnapshot t96FastCopy = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t96FirstHalf, t96Target, "", t95Now, "copy", "buffered", t96SrcKey, null);
                Assert(IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96FastCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, false, "buffered", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).ButtonLabel == "高速归档完成",
                    "Fast copy completion must display '高速归档完成'");
                SessionArchiveSnapshot t96StrictCut = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t96FirstHalf, t96Target, "", t95Now, "cut", "strict", t96SrcKey, null);
                Assert(IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCut, t96FirstHalf, t96SrcKey, t96Target, "", false, true, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).ButtonLabel == "安全剪切完成",
                    "Strict cut completion must display '安全剪切完成'");
                SessionArchiveSnapshot t96FastCut = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t96FirstHalf, t96Target, "", t95Now, "cut", "buffered", t96SrcKey, null);
                Assert(IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96FastCut, t96FirstHalf, t96SrcKey, t96Target, "", false, true, "buffered", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).ButtonLabel == "高速剪切完成",
                    "Fast cut completion must display '高速剪切完成'");

                // 96c. All invalidation triggers must exit green state immediately
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t95Items, t96SrcKey, t96Target, "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Selecting additional unarchived items must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, @"D:\Footage\OtherDir", "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Changing target directory must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, @"G:\DCIM", t96Target, "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Changing source card path must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, t96Target, t96Sec, true, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Enabling secondary backup after single-disk copy must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, true, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Switching Copy to Cut must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96FastCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Upgrading write mode from Fast to Strict must exit green completed button state");
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, false, "strict", null, DuplicateFilePolicy.OverwriteVerified).IsCompleted,
                    "Switching duplicate policy to OverwriteVerified must exit green completed button state");
                t96FirstHalf[0].TargetVerifyState = TargetVerifyState.Missing;
                Assert(!IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96StrictCopy, t96FirstHalf, t96SrcKey, t96Target, "", false, false, "strict", t96Target, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Target verify finding a Missing file must exit green completed button state");
                t96FirstHalf[0].ClearTargetVerifyState();

                // 96d. Incremental subset union merge into same destination keeps full selection green
                SessionArchiveSnapshot t96Merged = IngestHistoryStore.BuildSessionArchiveSnapshot(
                    t96SecondHalf, t96Target, "", t95Now.AddMinutes(1), "copy", "strict", t96SrcKey, t96StrictCopy);
                Assert(IngestHistoryStore.EvaluateStartButtonCompletedState(
                    t96Merged, t95Items, t96SrcKey, t96Target, "", false, false, "strict", null, DuplicateFilePolicy.SkipIdenticalRenameConflict).IsCompleted,
                    "Union-merged incremental snapshot must recognize all 10 completed items as green");

                Console.WriteLine("[97] Testing Multi-Monitor Popup MaxHeight Clamping Bounds...");
                // 4K @ 200% (1032 DIP work area) hits nominal caps comfortably
                Assert(ResponsiveLayoutHelper.ComputePopupMaxHeight(1032.0, 110.0, 320.0, 780.0) == 780.0,
                    "Settings popup on 1032 DIP screen must reach 780 DIP cap");
                Assert(ResponsiveLayoutHelper.ComputePopupMaxHeight(1032.0, 110.0, 260.0, 640.0) == 640.0,
                    "Toolbox popup on 1032 DIP screen must reach 640 DIP cap");
                // Compact 1366x768 @ 150% (~485 DIP work area) must shrink cleanly below work area ceiling
                double compactFilterH = ResponsiveLayoutHelper.ComputePopupMaxHeight(485.0, 110.0, 240.0, 560.0);
                Assert(compactFilterH == 375.0 && compactFilterH < 485.0,
                    "Filter popup on 485 DIP compact screen must clamp to 375 DIP (got " + compactFilterH + ")");
                // Extreme short secondary display (340 DIP) must never overflow work area even when minHeightDip > hardCeiling
                double ultraShortH = ResponsiveLayoutHelper.ComputePopupMaxHeight(340.0, 110.0, 320.0, 780.0);
                Assert(ultraShortH <= 308.0 && ultraShortH >= 180.0,
                    "Popup on ultra-short 340 DIP display must obey hardCeiling <= workH - 32 (got " + ultraShortH + ")");
                // Invalid / NaN work area falls back cleanly
                double nanFallbackH = ResponsiveLayoutHelper.ComputePopupMaxHeight(double.NaN, 110.0, 240.0, 560.0);
                Assert(nanFallbackH == 560.0, "NaN work area must fall back safely to 768 DIP reference");

                Console.WriteLine("[98] Testing Safe Left-Scroll MinHeight Clamping & Zero-Drift Tile Metric Invalidation...");
                Assert(ResponsiveLayoutHelper.ComputeSafeScrollChildMinHeight(0.0) == 0.0, "Zero viewport must yield 0 MinHeight");
                Assert(ResponsiveLayoutHelper.ComputeSafeScrollChildMinHeight(double.NaN) == 0.0, "NaN viewport must yield 0 MinHeight");
                Assert(ResponsiveLayoutHelper.ComputeSafeScrollChildMinHeight(double.PositiveInfinity) == 0.0, "Infinity viewport must yield 0 MinHeight");
                double[] sampleViewports = new double[] { 400.0, 623.33, 724.5, 899.9, 1032.0 };
                foreach (double vh in sampleViewports)
                {
                    double mh = ResponsiveLayoutHelper.ComputeSafeScrollChildMinHeight(vh);
                    Assert(mh > 0.0 && mh <= vh - 1.0,
                        string.Format("Safe scroll child MinHeight ({0}) must stay strictly below viewport ({1}) to avoid phantom scrollbars", mh, vh));
                }
                Exception staPanelErr = null;
                bool staPanelHeightPreserved = false;
                Thread staPanelThread = new Thread(delegate()
                {
                    try
                    {
                        VirtualizingTilePanel t98Panel = new VirtualizingTilePanel();
                        double beforeHeight = t98Panel.CurrentTileHeight;
                        t98Panel.InvalidateTileMetrics();
                        staPanelHeightPreserved = (t98Panel.CurrentTileHeight == beforeHeight);
                    }
                    catch (Exception exSta)
                    {
                        staPanelErr = exSta;
                    }
                });
                staPanelThread.SetApartmentState(ApartmentState.STA);
                staPanelThread.Start();
                staPanelThread.Join();
                Assert(staPanelErr == null && staPanelHeightPreserved,
                    "InvalidateTileMetrics must preserve current measured tile height until real container re-measure to avoid scroll jumps");

                Console.WriteLine("[99] Testing Selected-Scope Target Verification, Zero-Fallback & Selection Isolation...");
                string t99Root = Path.Combine(testRoot, "T99_VerifyScope");
                string t99Src = Path.Combine(t99Root, "Card");
                string t99Dst = Path.Combine(t99Root, "Dest");
                Directory.CreateDirectory(t99Src);
                Directory.CreateDirectory(Path.Combine(t99Dst, "H265"));
                string t99V1 = Path.Combine(t99Src, "CLIP_001.MOV");
                string t99V2 = Path.Combine(t99Src, "CLIP_002.MOV");
                string t99N1 = Path.Combine(t99Src, "DSC_0001.NEF");
                string t99N2 = Path.Combine(t99Src, "DSC_0002.NEF");
                string t99Other = Path.Combine(t99Src, "NOTE.TXT");
                File.WriteAllText(t99V1, "VIDEO-PAYLOAD-ONE-1234567890", Encoding.UTF8);
                File.WriteAllText(t99V2, "VIDEO-PAYLOAD-TWO-0987654321", Encoding.UTF8);
                File.WriteAllText(t99N1, "NEF-PAYLOAD-ONE-ABCDEF", Encoding.UTF8);
                File.WriteAllText(t99N2, "NEF-PAYLOAD-TWO-UVWXYZ", Encoding.UTF8);
                File.WriteAllText(t99Other, "SIDECAR-NOTE", Encoding.UTF8);
                // Only CLIP_001.MOV is already copied in target
                File.Copy(t99V1, Path.Combine(t99Dst, "H265", "CLIP_001.MOV"), true);

                MediaItem m99V1 = new MediaItem { SourcePath = t99V1, SourceRoot = t99Src, FileName = "CLIP_001.MOV", SizeBytes = new FileInfo(t99V1).Length, Category = MediaCategories.H265, Subcategory = "H.265", IsSelected = true };
                MediaItem m99V2 = new MediaItem { SourcePath = t99V2, SourceRoot = t99Src, FileName = "CLIP_002.MOV", SizeBytes = new FileInfo(t99V2).Length, Category = MediaCategories.H265, Subcategory = "H.265", IsSelected = true };
                MediaItem m99N1 = new MediaItem { SourcePath = t99N1, SourceRoot = t99Src, FileName = "DSC_0001.NEF", SizeBytes = new FileInfo(t99N1).Length, Category = MediaCategories.NEF, Subcategory = "NEF", IsSelected = false };
                MediaItem m99N2 = new MediaItem { SourcePath = t99N2, SourceRoot = t99Src, FileName = "DSC_0002.NEF", SizeBytes = new FileInfo(t99N2).Length, Category = MediaCategories.NEF, Subcategory = "NEF", IsSelected = false };
                MediaItem m99Other = new MediaItem { SourcePath = t99Other, SourceRoot = t99Src, FileName = "NOTE.TXT", SizeBytes = new FileInfo(t99Other).Length, Category = MediaCategories.Other, Subcategory = "Other", IsSelected = true };
                List<MediaItem> t99All = new List<MediaItem> { m99V1, m99V2, m99N1, m99N2, m99Other };

                // 1) Partial selection defaults strictly to selected visible items (hiding Other)
                TargetVerifyScopeResolution scopePartial = TargetDirectoryVerifier.ResolveVerifyScope(t99All, true, false);
                Assert(scopePartial.IsSelectedSubset && !scopePartial.FallbackFromZeroSelection && !scopePartial.WasForcedAllVisible,
                    "Partial selection must resolve to IsSelectedSubset=true");
                Assert(scopePartial.TotalVisibleCount == 4 && scopePartial.SelectedVisibleCount == 2 && scopePartial.Items.Count == 2,
                    "Partial selection must scope strictly to the 2 selected H.265 items (got " + scopePartial.Items.Count + ")");

                // 2) Forced full-card override includes all 4 visible items (still excluding hidden Other)
                TargetVerifyScopeResolution scopeForcedAll = TargetDirectoryVerifier.ResolveVerifyScope(t99All, true, true);
                Assert(!scopeForcedAll.IsSelectedSubset && scopeForcedAll.WasForcedAllVisible && scopeForcedAll.Items.Count == 4,
                    "forceAllVisible=true must expand scope to all 4 visible items");

                // 3) Zero-selection falls back gracefully to all visible items
                m99V1.IsSelected = false; m99V2.IsSelected = false;
                TargetVerifyScopeResolution scopeZero = TargetDirectoryVerifier.ResolveVerifyScope(t99All, true, false);
                Assert(!scopeZero.IsSelectedSubset && scopeZero.FallbackFromZeroSelection && scopeZero.Items.Count == 4,
                    "Zero selection must gracefully fall back to full visible card");

                // 4) All-visible selection resolves to full scope without subset banner noise
                m99V1.IsSelected = true; m99V2.IsSelected = true; m99N1.IsSelected = true; m99N2.IsSelected = true;
                TargetVerifyScopeResolution scopeAllSelected = TargetDirectoryVerifier.ResolveVerifyScope(t99All, true, false);
                Assert(!scopeAllSelected.IsSelectedSubset && !scopeAllSelected.FallbackFromZeroSelection && !scopeAllSelected.WasForcedAllVisible && scopeAllSelected.Items.Count == 4,
                    "All-selected card must resolve cleanly without IsSelectedSubset flag");

                // 5) Real on-disk verification on selected subset leaves unchecked NEFs unverified and untouched by SelectMissing
                m99N1.IsSelected = false; m99N2.IsSelected = false;
                TargetVerifyScopeResolution scopeRun = TargetDirectoryVerifier.ResolveVerifyScope(t99All, true, false);
                TargetVerifySummary t99Sum = TargetDirectoryVerifier.Verify(scopeRun.Items, t99Dst, new IngestRules(), TargetVerifyMode.Quick, CancellationToken.None, null);
                Assert(t99Sum.TotalCount == 2 && t99Sum.MatchedCount == 1 && t99Sum.MissingCount == 1 && t99Sum.ConflictCount == 0,
                    string.Format("Selected-subset verify expected 2 total / 1 matched / 1 missing, got {0}/{1}/{2}", t99Sum.TotalCount, t99Sum.MatchedCount, t99Sum.MissingCount));
                foreach (MediaItem it in t99All) it.ClearTargetVerifyState();
                foreach (TargetVerifyItemResult r in t99Sum.Items) r.Item.TargetVerifyState = r.State;
                Assert(m99V1.TargetVerifyState == TargetVerifyState.Matched && m99V2.TargetVerifyState == TargetVerifyState.Missing,
                    "Selected H.265 items must carry accurate Matched/Missing states");
                Assert(!m99N1.HasTargetVerifyState && !m99N2.HasTargetVerifyState,
                    "Unchecked NEF items must remain unverified (TargetVerifyState.None)");

                TargetVerifySelectionResult selSubsetMissing = TargetDirectoryVerifier.ApplyVerifyStateSelection(t99All, true, TargetVerifyState.Missing, false);
                Assert(selSubsetMissing.SelectedCount == 1 && selSubsetMissing.UncheckedCount == 1 && m99V2.IsSelected && !m99V1.IsSelected && !m99N1.IsSelected && !m99N2.IsSelected && !m99Other.IsSelected,
                    "SelectMissing after subset verify must keep ONLY missing H.265 checked and never re-check unchecked NEFs or hidden Other");

                // 6) Restrict-to-current-selection prevents DuplicateArchiveConfirmWindow SelectMissingOnly from pulling in unchecked full-card Missing items
                TargetVerifySummary t99FullSum = TargetDirectoryVerifier.Verify(scopeForcedAll.Items, t99Dst, new IngestRules(), TargetVerifyMode.Quick, CancellationToken.None, null);
                Assert(t99FullSum.TotalCount == 4 && t99FullSum.MatchedCount == 1 && t99FullSum.MissingCount == 3,
                    "Full-card verify expected 4 total / 1 matched / 3 missing");
                foreach (MediaItem it in t99All) it.ClearTargetVerifyState();
                foreach (TargetVerifyItemResult r in t99FullSum.Items) r.Item.TargetVerifyState = r.State;
                m99V1.IsSelected = true; m99V2.IsSelected = true; m99N1.IsSelected = false; m99N2.IsSelected = false;
                TargetVerifySelectionResult selRestricted = TargetDirectoryVerifier.ApplyVerifyStateSelection(t99All, true, TargetVerifyState.Missing, true);
                Assert(selRestricted.SelectedCount == 1 && selRestricted.UncheckedCount == 1 && selRestricted.PreservedUnselectedCount == 2 && m99V2.IsSelected && !m99N1.IsSelected && !m99N2.IsSelected,
                    "Restricted SelectMissing (from duplicate-archive dialog) must ONLY select missing items within the user's current selection");

                TargetVerifySelectionResult selFullMissing = TargetDirectoryVerifier.ApplyVerifyStateSelection(t99All, true, TargetVerifyState.Missing, false);
                Assert(selFullMissing.SelectedCount == 3 && m99V2.IsSelected && m99N1.IsSelected && m99N2.IsSelected && !m99V1.IsSelected && !m99Other.IsSelected,
                    "Banner SelectMissing after explicit full-card verify must select all 3 visible Missing items");

                Console.WriteLine("[100] Testing Multi-Batch Union Guard, Byte-Ratio Interception & Fast On-Disk Pre-Match...");
                string t100Root = Path.Combine(testRoot, "T100_DupGuardUpgrade");
                string t100Target = Path.Combine(t100Root, "Target");
                string t100Hist = Path.Combine(t100Root, "history.json");
                Directory.CreateDirectory(Path.Combine(t100Target, "NEF"));
                Directory.CreateDirectory(Path.Combine(t100Target, "H265"));
                Directory.CreateDirectory(Path.Combine(t100Target, "JPG"));

                DateTime t100Now = new DateTime(2026, 12, 19, 5, 0, 0, DateTimeKind.Utc);
                List<MediaItem> t100All = new List<MediaItem>();
                for (int k = 1; k <= 10; k++)
                {
                    string cat = k <= 4 ? MediaCategories.NEF : (k <= 7 ? MediaCategories.H265 : MediaCategories.JPG);
                    string ext = k <= 4 ? ".NEF" : (k <= 7 ? ".MOV" : ".JPG");
                    string sub = k <= 4 ? "NEF" : (k <= 7 ? "H265" : "JPG");
                    string fn = string.Format("B100_{0:0000}{1}", k, ext);
                    File.WriteAllBytes(Path.Combine(t100Target, sub, fn), new byte[] { (byte)k, 9, 8, 7 });
                    t100All.Add(new MediaItem
                    {
                        FileName = fn,
                        Category = cat,
                        SizeBytes = 10L * 1024L * 1024L + k * 100L,
                        ModifiedUnixSeconds = 1797650000 + k
                    });
                }
                // Archive in 3 separate small batches (40% + 30% + 30%): no single record reaches 50%!
                IngestHistoryStore.RecordBatchArchiveToFile(t100Hist, t100All.Take(4).ToList(), t100Target, "", "copy");
                IngestHistoryStore.RecordBatchArchiveToFile(t100Hist, t100All.Skip(4).Take(3).ToList(), t100Target, "", "copy");
                IngestHistoryStore.RecordBatchArchiveToFile(t100Hist, t100All.Skip(7).Take(3).ToList(), t100Target, "", "copy");

                DuplicateArchivePromptInfo p100Union = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t100All, t100Target, "", false, false, null, t100Hist, t100Now, true, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p100Union.ShouldPrompt && p100Union.IsExactFullMatch && p100Union.MatchedSelectedCount == 10,
                    "Multi-batch union across same target dir must intercept full re-archive (got matched=" + p100Union.MatchedSelectedCount + ")");

                // 100b. Byte-ratio interception: 2 huge videos (600 MB = 85.7% bytes, only 20% count) + 8 small photos (100 MB)
                string t100ByteTarget = Path.Combine(t100Root, "ByteTarget");
                string t100ByteHist = Path.Combine(t100Root, "byte_history.json");
                Directory.CreateDirectory(Path.Combine(t100ByteTarget, "H265"));
                File.WriteAllBytes(Path.Combine(t100ByteTarget, "H265", "BIG_1.MOV"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(t100ByteTarget, "H265", "BIG_2.MOV"), new byte[] { 2 });
                List<MediaItem> t100ByteItems = new List<MediaItem>();
                MediaItem big1 = new MediaItem { FileName = "BIG_1.MOV", Category = MediaCategories.H265, SizeBytes = 300L * 1024L * 1024L, ModifiedUnixSeconds = 1797651001 };
                MediaItem big2 = new MediaItem { FileName = "BIG_2.MOV", Category = MediaCategories.H265, SizeBytes = 300L * 1024L * 1024L, ModifiedUnixSeconds = 1797651002 };
                t100ByteItems.Add(big1);
                t100ByteItems.Add(big2);
                for (int k = 1; k <= 8; k++)
                {
                    t100ByteItems.Add(new MediaItem
                    {
                        FileName = string.Format("SMALL_{0:00}.NEF", k),
                        Category = MediaCategories.NEF,
                        SizeBytes = 12L * 1024L * 1024L,
                        ModifiedUnixSeconds = 1797652000 + k
                    });
                }
                IngestHistoryStore.RecordBatchArchiveToFile(t100ByteHist, new List<MediaItem> { big1, big2 }, t100ByteTarget, "", "copy");

                // Subset-verified huge videos + newly checked unverified photos -> Layer 1 MUST intercept and ask to verify (AlreadyVerifiedCurrentTarget=false)
                big1.TargetVerifyState = TargetVerifyState.Matched;
                big2.TargetVerifyState = TargetVerifyState.Matched;
                DuplicateArchivePromptInfo p100ByteLayer1 = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t100ByteItems, t100ByteTarget, "", false, false, null, t100ByteHist, t100Now, true, t100ByteTarget, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p100ByteLayer1.ShouldPrompt && !p100ByteLayer1.AlreadyVerifiedCurrentTarget && p100ByteLayer1.MatchedSelectedCount == 2 && p100ByteLayer1.MatchedSelectedBytes == 600L * 1024L * 1024L,
                    "Subset-verified 85%-byte overlap with newly added unverified items must still intercept and recommend full verify");

                // History-only byte-ratio interception (no verify state)
                big1.ClearTargetVerifyState();
                big2.ClearTargetVerifyState();
                DuplicateArchivePromptInfo p100ByteHist = IngestHistoryStore.EvaluateDuplicateArchiveGuard(
                    t100ByteItems, t100ByteTarget, "", false, false, null, t100ByteHist, t100Now, true, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p100ByteHist.ShouldPrompt && p100ByteHist.MatchedSelectedCount == 2 && p100ByteHist.MatchedSelectedBytes == 600L * 1024L * 1024L,
                    "History byte-ratio (>=50% bytes & >=500MB) must intercept even when file count ratio is only 20%");

                // 100c. Fast on-disk name+size pre-match fallback (no history / aborted batch / external copy)
                string t100PreTarget = Path.Combine(t100Root, "PreMatchTarget");
                Directory.CreateDirectory(Path.Combine(t100PreTarget, "H265"));
                byte[] p100Payload = new byte[4096];
                for (int b = 0; b < p100Payload.Length; b++) p100Payload[b] = (byte)(b & 0xFF);
                File.WriteAllBytes(Path.Combine(t100PreTarget, "H265", "EXT_01.MOV"), p100Payload);
                File.WriteAllBytes(Path.Combine(t100PreTarget, "H265", "EXT_02.MOV"), p100Payload);
                File.WriteAllBytes(Path.Combine(t100PreTarget, "H265", "EXT_03.MOV"), p100Payload);
                List<MediaItem> t100PreSel = new List<MediaItem>
                {
                    new MediaItem { FileName = "EXT_01.MOV", Category = MediaCategories.H265, SizeBytes = 4096 },
                    new MediaItem { FileName = "EXT_02.MOV", Category = MediaCategories.H265, SizeBytes = 4096 },
                    new MediaItem { FileName = "EXT_03.MOV", Category = MediaCategories.H265, SizeBytes = 4096 }
                };
                DuplicateArchivePromptInfo p100PreHit = TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                    t100PreSel, t100PreTarget, false, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                Assert(p100PreHit.ShouldPrompt && p100PreHit.IsOnDiskPreMatch && p100PreHit.IsExactFullMatch && p100PreHit.MatchedSelectedCount == 3,
                    "Quick on-disk name+size pre-match must catch existing files even when history is absent");

                // After verifying those items as Missing, pre-match MUST NOT re-trigger loop
                foreach (MediaItem it in t100PreSel) it.TargetVerifyState = TargetVerifyState.Missing;
                Assert(!TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                    t100PreSel, t100PreTarget, false, t100PreTarget, DuplicateFilePolicy.SkipIdenticalRenameConflict).ShouldPrompt,
                    "Quick on-disk pre-match must respect fresh verification and never loop");
                foreach (MediaItem it in t100PreSel) it.ClearTargetVerifyState();
                Assert(!TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                    t100PreSel, t100PreTarget, false, null, DuplicateFilePolicy.OverwriteVerified).ShouldPrompt,
                    "Quick on-disk pre-match must bypass under OverwriteVerified policy");

                // ---------------------------------------------------------
                // 101. Photo Aspect Ratio, FX/DX Image Area & NEF SubIFD Full-Res Parsing
                // ---------------------------------------------------------
                Console.WriteLine("[101] Testing Photo Aspect Ratio, Nikon FX/DX Image Area & NEF SubIFD Full-Res Parsing...");
                Assert(MediaItem.FormatAspectRatio(6048, 4032) == "3:2"
                    && MediaItem.FormatAspectRatio(6064, 4040) == "3:2"
                    && MediaItem.FormatAspectRatio(4032, 6048) == "2:3"
                    && MediaItem.FormatAspectRatio(8256, 4640) == "16:9"
                    && MediaItem.FormatAspectRatio(4640, 8256) == "9:16"
                    && MediaItem.FormatAspectRatio(5504, 5504) == "1:1"
                    && MediaItem.FormatAspectRatio(6880, 5504) == "5:4"
                    && MediaItem.FormatAspectRatio(4000, 3000) == "4:3",
                    "Standard camera aspect ratios must snap accurately for landscape, portrait, and square frames");

                MediaItem t101FxPort = new MediaItem { MediaWidth = 4032, MediaHeight = 6048, ImageAreaLabel = "FX" };
                MediaItem t101DxLand = new MediaItem { MediaWidth = 5392, MediaHeight = 3592, ImageAreaLabel = "DX" };
                MediaItem t101SqFx = new MediaItem { MediaWidth = 5504, MediaHeight = 5504, ImageAreaLabel = "FX" };
                MediaItem t101NoDimFx = new MediaItem { PortraitOrientationHint = true, ImageAreaLabel = "FX" };
                Assert(t101FxPort.ResolutionSummary == "4032×6048 · 2:3 · 竖屏 · FX"
                    && t101DxLand.ResolutionSummary == "5392×3592 · 3:2 · 横屏 · DX"
                    && t101SqFx.ResolutionSummary == "5504×5504 · 1:1 · FX"
                    && t101NoDimFx.ResolutionSummary == "竖屏 · FX",
                    "ResolutionSummary must combine pixels, aspect ratio, orientation (omitted for 1:1), and FX/DX image area");

                Assert(MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(11, 6064, 4040, 6064, 4040, 46.0, 46) == "FX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(2, 6064, 4040, 3984, 2656, 46.0, 69) == "DX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(12, 5568, 3712, 5568, 3712, 35.0, 52) == "DX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(17, 8288, 5520, 5520, 5520, 50.0, 63) == "FX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(18, 5568, 3712, 3712, 3712, 35.0, 52) == "DX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(6, 8288, 5520, 8288, 4640, 50.0, 50) == "FX"
                    && MediaMetadataParser.DecodeNikonCropHiSpeedImageArea(6, 8288, 5520, 5408, 3040, 50.0, 75) == "DX",
                    "Nikon CropHiSpeed (0x001B) must decode FX/DX/1:1/16:9 image areas accurately");

                Assert(MediaMetadataParser.ResolveImageAreaFallback("NIKON CORPORATION", "NIKON ZR", 46.0, 46, 6048, 4032) == "FX"
                    && MediaMetadataParser.ResolveImageAreaFallback("NIKON CORPORATION", "NIKON ZR", 46.0, 69, 3984, 2656) == "DX"
                    && MediaMetadataParser.ResolveImageAreaFallback("SONY", "ILCE-7M4", 50.0, 50, 7008, 4672) == "全画幅"
                    && MediaMetadataParser.ResolveImageAreaFallback("FUJIFILM", "X-T5", 35.0, 53, 7728, 5152) == "APS-C"
                    && MediaMetadataParser.ResolveImageAreaFallback("OM Digital Solutions", "OM-1", 25.0, 50, 5184, 3888) == "M4/3"
                    && MediaMetadataParser.ResolveImageAreaFallback("FUJIFILM", "GFX100 II", 80.0, 63, 11648, 8736) == "中画幅",
                    "EXIF 35mm-equivalent crop factor fallback must detect FX/DX for Nikon and sensor formats for other brands");

                // End-to-end synthetic Nikon NEF with 160x120 IFD0 thumb + SubIFD0 full RAW (6064x4040, DefaultCropSize 6048x4032) + Orientation=6 + CropHiSpeed
                string t101FxNef = Path.Combine(testRoot, "t101_zr_fx.nef");
                string t101DxNef = Path.Combine(testRoot, "t101_zr_dx.nef");
                WriteSyntheticSubIfdCropNef(t101FxNef, 6, 6064, 4040, 6048, 4032, 11, 6064, 4040, 6064, 4040, 46, 46);
                WriteSyntheticSubIfdCropNef(t101DxNef, 1, 3984, 2656, 3984, 2656, 2, 6064, 4040, 3984, 2656, 46, 69);

                NefInspectionResult t101FxParsed = MediaMetadataParser.InspectNefShootingMode(t101FxNef);
                Assert(t101FxParsed.PixelWidth == 6048 && t101FxParsed.PixelHeight == 4032
                    && t101FxParsed.DisplayWidth == 4032 && t101FxParsed.DisplayHeight == 6048
                    && t101FxParsed.IsPortraitHint && t101FxParsed.ImageAreaLabel == "FX",
                    string.Format("Portrait FX NEF must ignore 160x120 IFD0 thumb and read 4032x6048 FX (got {0}x{1} area='{2}')",
                        t101FxParsed.DisplayWidth, t101FxParsed.DisplayHeight, t101FxParsed.ImageAreaLabel));

                NefInspectionResult t101DxParsed = MediaMetadataParser.InspectNefShootingMode(t101DxNef);
                Assert(t101DxParsed.DisplayWidth == 3984 && t101DxParsed.DisplayHeight == 2656
                    && !t101DxParsed.IsPortraitHint && t101DxParsed.ImageAreaLabel == "DX",
                    string.Format("Landscape DX NEF must read 3984x2656 DX (got {0}x{1} area='{2}')",
                        t101DxParsed.DisplayWidth, t101DxParsed.DisplayHeight, t101DxParsed.ImageAreaLabel));

                // ---------------------------------------------------------
                // 102. Settings Reset Modes (Appearance-Only Reset vs Full Factory Reset)
                // ---------------------------------------------------------
                Console.WriteLine("[102] Testing Settings Reset Modes (Appearance-Only Reset vs Full Factory Reset)...");
                IngestSettings t102Set = IngestSettings.CreateDefault();
                t102Set.ThemeMode = "light";
                t102Set.DarkTheme = false;
                t102Set.ThemeAccentId = "pudding";
                t102Set.CustomAccentHex = "#FF123456";
                t102Set.ThemeBackgroundId = "pudding";
                t102Set.CustomBackgroundHex = "#FFFBF2D6";
                t102Set.UiFontScale = 1.25;
                t102Set.HideEmptyCategoryCards = true;
                t102Set.HideOtherCategoryCard = true;
                t102Set.ThumbnailFitMode = "cover";
                t102Set.ThumbnailAspectRatio = "16:9";
                t102Set.PureImageGridMode = true;
                t102Set.TargetRootDir = @"D:\Projects\KeepMe";
                t102Set.FavoriteTargetRootDirs = new List<string> { @"D:\Projects\FavA" };
                t102Set.GroupPixelShift = true;
                t102Set.WriteVerifyMode = "buffered";
                t102Set.ExportMhlCsv = true;
                t102Set.CloseBehavior = 0;
                t102Set.PreventSystemSleep = false;
                t102Set.SkipSafeCutConfirm = true;
                t102Set.MainWindowBounds = new WindowBoundsState { Left = 80, Top = 60, Width = 1440, Height = 900, Maximized = false };

                // 102a. ResetAppearanceToDefaults restores all appearance-popup settings while preserving settings/workflow options
                t102Set.ResetAppearanceToDefaults();
                Assert(t102Set.ThemeMode == "system"
                    && t102Set.DarkTheme == Win11Backdrop.IsSystemDarkTheme()
                    && t102Set.ThemeAccentId == "blue"
                    && t102Set.CustomAccentHex == "#FF0078D4"
                    && t102Set.ThemeBackgroundId == "mica"
                    && t102Set.CustomBackgroundHex == "#FF181A1F"
                    && Math.Abs(t102Set.UiFontScale - 1.0) < 0.001
                    && t102Set.ThumbnailFitMode == "contain"
                    && t102Set.ThumbnailAspectRatio == "3:2"
                    && !t102Set.PureImageGridMode,
                    "ResetAppearanceToDefaults must restore all appearance-popup fields (including grid view options) to factory defaults");
                Assert(t102Set.TargetRootDir == @"D:\Projects\KeepMe"
                    && t102Set.FavoriteTargetRootDirs.Count == 1
                    && t102Set.HideEmptyCategoryCards
                    && t102Set.HideOtherCategoryCard
                    && t102Set.GroupPixelShift
                    && t102Set.WriteVerifyMode == "buffered"
                    && t102Set.ExportMhlCsv
                    && t102Set.CloseBehavior == 0
                    && !t102Set.PreventSystemSleep
                    && t102Set.SkipSafeCutConfirm
                    && t102Set.MainWindowBounds != null,
                    "ResetAppearanceToDefaults must NOT wipe target paths, favorites, category-visibility filters, sorting rules, SkipSafeCutConfirm, or general settings");

                // 102b. ResetAllToDefaults produces a clean factory-default configuration (restoring SkipSafeCutConfirm=false) and roundtrips JSON cleanly
                string t102PersistedPath = Path.Combine(testRoot, "t102_skip_cut_saved.json");
                SettingsStore.SaveToFile(t102Set, t102PersistedPath);
                Assert(SettingsStore.LoadFromFile(t102PersistedPath).SkipSafeCutConfirm,
                    "SkipSafeCutConfirm=true must persist cleanly across JSON save/load");

                IngestSettings t102Full = IngestSettings.ResetAllToDefaults();
                string t102JsonPath = Path.Combine(testRoot, "t102_reset_all.json");
                SettingsStore.SaveToFile(t102Full, t102JsonPath);
                IngestSettings t102Reload = SettingsStore.LoadFromFile(t102JsonPath);
                Assert(t102Reload.ThemeMode == "system"
                    && t102Reload.DarkTheme == Win11Backdrop.IsSystemDarkTheme()
                    && t102Reload.ThemeAccentId == "blue"
                    && t102Reload.ThemeBackgroundId == "mica"
                    && Math.Abs(t102Reload.UiFontScale - 1.0) < 0.001
                    && !t102Reload.HideEmptyCategoryCards
                    && !t102Reload.HideOtherCategoryCard
                    && !t102Reload.ExportMhlCsv
                    && string.IsNullOrEmpty(t102Reload.TargetRootDir)
                    && t102Reload.FavoriteTargetRootDirs.Count == 0
                    && !t102Reload.GroupPixelShift
                    && t102Reload.WriteVerifyMode == "strict"
                    && t102Reload.CloseBehavior == 2
                    && t102Reload.PreventSystemSleep
                    && !t102Reload.SkipSafeCutConfirm
                    && t102Reload.MainWindowBounds == null,
                    "ResetAllToDefaults must restore all application settings (including SkipSafeCutConfirm=false) and serialize cleanly");

                // ---------------------------------------------------------
                // 103. Uninstall Assistant Cleanup Helper (Allowlist Guard, Stats & Safe Removal)
                // ---------------------------------------------------------
                Console.WriteLine("[103] Testing Uninstall Assistant Cleanup Helper (Allowlist Guard, Stats & Safe Removal)...");
                string t103Base = Path.Combine(testRoot, "t103_uninstall");
                string t103AppRoot = Path.Combine(t103Base, "Roaming", "Pudding");
                string t103LocalRoot = Path.Combine(t103Base, "Local", "Pudding");
                string t103TempRoot = Path.Combine(t103Base, "Temp", "Pudding");
                string t103UserArchive = Path.Combine(t103Base, "UserFootage");

                Directory.CreateDirectory(Path.Combine(t103AppRoot, "logs"));
                Directory.CreateDirectory(Path.Combine(t103LocalRoot, "ThumbCache"));
                Directory.CreateDirectory(t103UserArchive);

                string t103RoFile = Path.Combine(t103AppRoot, "settings.json");
                File.WriteAllText(t103RoFile, "{\"SettingsVersion\":3}");
                File.SetAttributes(t103RoFile, FileAttributes.ReadOnly);
                File.WriteAllText(Path.Combine(t103AppRoot, "logs", "crash_test.log"), "sample crash log");
                File.WriteAllBytes(Path.Combine(t103LocalRoot, "ThumbCache", "abc.jpg"), new byte[2048]);
                File.WriteAllText(Path.Combine(t103UserArchive, "DSC_0001.NEF"), "precious footage");

                List<PuddingCleanupTarget> t103Targets = PuddingCleanupHelper.InspectTargets(t103AppRoot, t103LocalRoot, t103TempRoot, false);
                Assert(t103Targets.Count == 2
                    && t103Targets[0].Id == "appdata" && t103Targets[0].Exists && t103Targets[0].FileCount == 2 && t103Targets[0].TotalBytes > 0
                    && t103Targets[1].Id == "local_cache" && t103Targets[1].Exists && t103Targets[1].FileCount == 1 && t103Targets[1].TotalBytes == 2048,
                    "InspectTargets must count files/bytes accurately and hide non-existent Temp folder by default");

                List<string> t103Allowed = new List<string> { t103AppRoot, t103LocalRoot, t103TempRoot };
                Assert(PuddingCleanupHelper.IsAllowedPuddingDirectory(t103AppRoot, t103Allowed)
                    && PuddingCleanupHelper.IsAllowedPuddingDirectory(t103LocalRoot, t103Allowed)
                    && !PuddingCleanupHelper.IsAllowedPuddingDirectory(t103UserArchive, t103Allowed)
                    && !PuddingCleanupHelper.IsAllowedPuddingDirectory(Path.Combine(t103Base, "Roaming"), t103Allowed)
                    && !PuddingCleanupHelper.IsAllowedPuddingDirectory(@"C:\", t103Allowed)
                    && !PuddingCleanupHelper.IsAllowedPuddingDirectory(@"\\server\share\Pudding", t103Allowed)
                    && !PuddingCleanupHelper.IsAllowedPuddingDirectory(Path.Combine(t103AppRoot, "..", "Pudding"), t103Allowed),
                    "Allowlist guard must permit ONLY exact canonical Pudding directories and reject external/parent/root/UNC/traversal paths");

                // Attempt to delete only t103AppRoot + sneaky external user archive -> user archive MUST be blocked & untouched!
                PuddingCleanupResult t103Partial = PuddingCleanupHelper.DeleteAllowedDirectories(
                    new List<string> { t103AppRoot, t103UserArchive }, t103Allowed);
                Assert(!t103Partial.AllSucceeded && t103Partial.FailedPaths.Count == 1
                    && !Directory.Exists(t103AppRoot) && t103Partial.DeletedDirectories == 1 && t103Partial.DeletedFiles == 2
                    && Directory.Exists(t103LocalRoot)
                    && File.Exists(Path.Combine(t103UserArchive, "DSC_0001.NEF")),
                    "Cleanup must delete ReadOnly files in selected Pudding dir while leaving unchecked dirs & external user footage 100% untouched");

                // Clean remaining local cache dir cleanly
                PuddingCleanupResult t103Second = PuddingCleanupHelper.DeleteAllowedDirectories(
                    new List<string> { t103LocalRoot }, t103Allowed);
                Assert(t103Second.AllSucceeded && !Directory.Exists(t103LocalRoot) && t103Second.DeletedFiles == 1 && t103Second.FreedBytes == 2048,
                    "Second cleanup must remove local cache dir and report exact freed bytes");

                // ---------------------------------------------------------
                // 104. HDR/HLG NEF Embedded HEVC Preview Wrapper, HLG->sRGB LUT & 4:3 Letterbox Crop
                // ---------------------------------------------------------
                Console.WriteLine("[104] Testing HDR/HLG NEF HEVC->HEIF Wrapper, BT.2100 HLG->sRGB LUT & 4:3 Letterbox Crop...");
                // 104a. Synthetic Annex-B HEVC frame wraps cleanly into valid ISO-BMFF HEIF (ftyp/meta/hvcC/ispe/pixi/iloc/mdat)
                byte[] t104Vps = new byte[] { 0x40, 0x01, 0x0C, 0x01, 0xFF, 0xFF, 0x02, 0x20, 0x00, 0x00, 0x03, 0x00, 0xB0, 0x10, 0x00, 0x00, 0x03, 0x00, 0x00, 0x78, 0x70, 0x24 };
                byte[] t104Sps = new byte[] { 0x42, 0x01, 0x01, 0x02, 0x20, 0x00, 0x00, 0x03, 0x00, 0xB0, 0x10, 0x00, 0x00, 0x03, 0x00, 0x00, 0x78, 0xA0, 0x03, 0x30 };
                byte[] t104Pps = new byte[] { 0x44, 0x01, 0xC0, 0x10, 0x91, 0x81, 0xD8, 0xC8 };
                byte[] t104Idr = new byte[1200];
                t104Idr[0] = 0x26; t104Idr[1] = 0x01; t104Idr[2] = 0xAC; t104Idr[3] = 0x10;
                byte[] t104Sc = new byte[] { 0, 0, 0, 1 };
                byte[] t104AnnexB = ConcatBytes(t104Sc, t104Vps, t104Sc, t104Sps, t104Sc, t104Pps, t104Sc, t104Idr);
                byte[] t104Heic = IngestThumbnailService.WrapHevcAnnexBToHeic(t104AnnexB, 1620, 1080, 10);
                Assert(t104Heic != null && t104Heic.Length > t104Idr.Length + 120,
                    "WrapHevcAnnexBToHeic must produce a non-empty HEIF container for valid Annex-B HEVC");
                string t104Ascii = Encoding.ASCII.GetString(t104Heic);
                Assert(t104Ascii.Contains("ftypmif1") && t104Ascii.Contains("heic")
                    && t104Ascii.Contains("hvcC") && t104Ascii.Contains("ispe")
                    && t104Ascii.Contains("pixi") && t104Ascii.Contains("iloc") && t104Ascii.Contains("mdat"),
                    "Wrapped HEIF container must contain ftyp/mif1/heic, hvcC, ispe, pixi, iloc, and mdat boxes");
                Assert(IngestThumbnailService.WrapHevcAnnexBToHeic(new byte[] { 1, 2, 3, 4 }, 1620, 1080, 10) == null,
                    "WrapHevcAnnexBToHeic must reject malformed non-Annex-B payloads safely");

                // 104b. BT.2100 HLG->sRGB LUT lifts dark HLG midtones into balanced SDR and rolls specular highlights cleanly
                byte[] t104HlgPx = new byte[4 * 4 * 4];
                for (int pxIdx = 0; pxIdx < 16; pxIdx++)
                {
                    int o = pxIdx * 4;
                    if (pxIdx < 8)
                    {
                        // Typical overcast HLG sky pixel (R=72, G=79, B=83)
                        t104HlgPx[o] = 83; t104HlgPx[o + 1] = 79; t104HlgPx[o + 2] = 72; t104HlgPx[o + 3] = 255;
                    }
                    else
                    {
                        // High HDR highlight (235/255) -> must roll smoothly without wrap or saturation clipping artifacts
                        t104HlgPx[o] = 235; t104HlgPx[o + 1] = 235; t104HlgPx[o + 2] = 235; t104HlgPx[o + 3] = 255;
                    }
                }
                System.Windows.Media.Imaging.BitmapSource t104HlgBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, t104HlgPx, 16);
                t104HlgBmp.Freeze();
                System.Windows.Media.Imaging.BitmapSource t104Mapped = IngestThumbnailService.ApplyHlgToSrgbToneMap(t104HlgBmp);
                Assert(t104Mapped != null && t104Mapped.IsFrozen && t104Mapped.PixelWidth == 4 && t104Mapped.PixelHeight == 4,
                    "ApplyHlgToSrgbToneMap must return a frozen same-dimension BitmapSource");
                byte[] t104OutPx = new byte[64];
                t104Mapped.CopyPixels(t104OutPx, 16, 0);
                // Midtone green should lift from 79 (~31% HLG) into healthy SDR range (100..150)
                Assert(t104OutPx[1] >= 100 && t104OutPx[1] <= 155,
                    "HLG->sRGB tone map must lift 31% HLG midtone into balanced SDR range (got G=" + t104OutPx[1] + ")");
                // Bright HDR pixel must stay high (>= 240) and monotonic without overflow
                Assert(t104OutPx[32] >= 240 && t104OutPx[33] >= 240 && t104OutPx[34] >= 240,
                    "HLG->sRGB tone map must roll HDR specular highlights smoothly near white");

                // 104c. 4:3 letterbox black-bar crop strips 7px top/bottom bars on 160x120 -> 160x106, leaves normal photos intact
                int t104W = 160, t104H = 120;
                byte[] t104BarPx = new byte[t104W * t104H * 4];
                byte[] t104FullPx = new byte[t104W * t104H * 4];
                for (int y = 0; y < t104H; y++)
                {
                    for (int x = 0; x < t104W; x++)
                    {
                        int o = (y * t104W + x) * 4;
                        t104FullPx[o] = 90; t104FullPx[o + 1] = 110; t104FullPx[o + 2] = 130; t104FullPx[o + 3] = 255;
                        bool inBar = (y < 7 || y >= t104H - 7);
                        t104BarPx[o] = inBar ? (byte)0 : (byte)90;
                        t104BarPx[o + 1] = inBar ? (byte)0 : (byte)110;
                        t104BarPx[o + 2] = inBar ? (byte)0 : (byte)130;
                        t104BarPx[o + 3] = 255;
                    }
                }
                System.Windows.Media.Imaging.BitmapSource t104BarBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    t104W, t104H, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, t104BarPx, t104W * 4);
                t104BarBmp.Freeze();
                System.Windows.Media.Imaging.BitmapSource t104Cropped = IngestThumbnailService.CropLetterboxBlackBars(t104BarBmp);
                Assert(t104Cropped != null && t104Cropped.PixelWidth == 160 && t104Cropped.PixelHeight == 106,
                    "CropLetterboxBlackBars must crop 160x120 with 7px bars to exact 160x106 3:2 (got " + t104Cropped.PixelWidth + "x" + t104Cropped.PixelHeight + ")");

                System.Windows.Media.Imaging.BitmapSource t104FullBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    t104W, t104H, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, t104FullPx, t104W * 4);
                t104FullBmp.Freeze();
                System.Windows.Media.Imaging.BitmapSource t104Untouched = IngestThumbnailService.CropLetterboxBlackBars(t104FullBmp);
                Assert(t104Untouched != null && t104Untouched.PixelWidth == 160 && t104Untouched.PixelHeight == 120,
                    "CropLetterboxBlackBars must leave normal unbarred 4:3 images untouched");

                // 104d. Synthetic HDR NEF TIFF with tiny IFD0 JPEG + SubIFD[0] 320x212 HEVC + SubIFD[2] 1620x1080 HEVC
                string t104HdrNef = Path.Combine(testRoot, "synthetic_hdr.NEF");
                byte[] t104SmallHevc = ConcatBytes(t104Sc, t104Vps, t104Sc, t104Sps, t104Sc, t104Pps, t104Sc, new byte[] { 0x26, 0x01, 0xAC, 0x10 }, new byte[1100]);
                byte[] t104BigHevc = ConcatBytes(t104Sc, t104Vps, t104Sc, t104Sps, t104Sc, t104Pps, t104Sc, new byte[] { 0x26, 0x01, 0xAC, 0x10 }, new byte[4800]);
                byte[] t104TinyJpg = new byte[2048];
                t104TinyJpg[0] = 0xFF; t104TinyJpg[1] = 0xD8; t104TinyJpg[2] = 0xFF; t104TinyJpg[3] = 0xDB;
                t104TinyJpg[t104TinyJpg.Length - 2] = 0xFF; t104TinyJpg[t104TinyJpg.Length - 1] = 0xD9;
                {
                    byte[] nef = new byte[16384];
                    nef[0] = (byte)'I'; nef[1] = (byte)'I'; WriteLeU16(nef, 2, 42); WriteLeU32(nef, 4, 8);
                    // IFD0 @ 8: Orientation(0x0112)=8, SubIFDs(0x014A)=2 @ 200, JpegOffset(0x0201)=@2000, JpegLen(0x0202)=2048
                    WriteLeU16(nef, 8, 4);
                    WriteLeU16(nef, 10, 0x0112); WriteLeU16(nef, 12, 3); WriteLeU32(nef, 14, 1); WriteLeU16(nef, 18, 8);
                    WriteLeU16(nef, 22, 0x014A); WriteLeU16(nef, 24, 4); WriteLeU32(nef, 26, 2); WriteLeU32(nef, 30, 200);
                    WriteLeU16(nef, 34, 0x0201); WriteLeU16(nef, 36, 4); WriteLeU32(nef, 38, 1); WriteLeU32(nef, 42, 2000);
                    WriteLeU16(nef, 46, 0x0202); WriteLeU16(nef, 48, 4); WriteLeU32(nef, 50, 1); WriteLeU32(nef, 54, (uint)t104TinyJpg.Length);
                    // SubIFD offsets array @ 200: SubIFD0 @ 300, SubIFD1 @ 600
                    WriteLeU32(nef, 200, 300);
                    WriteLeU32(nef, 204, 600);
                    // BitsPerSample=(10,10,10) @ 220
                    WriteLeU16(nef, 220, 10); WriteLeU16(nef, 222, 10); WriteLeU16(nef, 224, 10);
                    // SubIFD0 @ 300: 320x212 HEVC @ 4200
                    WriteLeU16(nef, 300, 7);
                    WriteLeU16(nef, 302, 0x00FE); WriteLeU16(nef, 304, 4); WriteLeU32(nef, 306, 1); WriteLeU32(nef, 310, 1);
                    WriteLeU16(nef, 314, 0x0100); WriteLeU16(nef, 316, 4); WriteLeU32(nef, 318, 1); WriteLeU32(nef, 322, 320);
                    WriteLeU16(nef, 326, 0x0101); WriteLeU16(nef, 328, 4); WriteLeU32(nef, 330, 1); WriteLeU32(nef, 334, 212);
                    WriteLeU16(nef, 338, 0x0102); WriteLeU16(nef, 340, 3); WriteLeU32(nef, 342, 3); WriteLeU32(nef, 346, 220);
                    WriteLeU16(nef, 350, 0x0103); WriteLeU16(nef, 352, 3); WriteLeU32(nef, 354, 1); WriteLeU16(nef, 358, 34713);
                    WriteLeU16(nef, 362, 0x0111); WriteLeU16(nef, 364, 4); WriteLeU32(nef, 366, 1); WriteLeU32(nef, 370, 4200);
                    WriteLeU16(nef, 374, 0x0117); WriteLeU16(nef, 376, 4); WriteLeU32(nef, 378, 1); WriteLeU32(nef, 382, (uint)t104SmallHevc.Length);
                    // SubIFD1 @ 600: 1620x1080 HEVC @ 6000
                    WriteLeU16(nef, 600, 7);
                    WriteLeU16(nef, 602, 0x00FE); WriteLeU16(nef, 604, 4); WriteLeU32(nef, 606, 1); WriteLeU32(nef, 610, 1);
                    WriteLeU16(nef, 614, 0x0100); WriteLeU16(nef, 616, 4); WriteLeU32(nef, 618, 1); WriteLeU32(nef, 622, 1620);
                    WriteLeU16(nef, 626, 0x0101); WriteLeU16(nef, 628, 4); WriteLeU32(nef, 630, 1); WriteLeU32(nef, 634, 1080);
                    WriteLeU16(nef, 638, 0x0102); WriteLeU16(nef, 640, 3); WriteLeU32(nef, 642, 3); WriteLeU32(nef, 646, 220);
                    WriteLeU16(nef, 650, 0x0103); WriteLeU16(nef, 652, 3); WriteLeU32(nef, 654, 1); WriteLeU16(nef, 658, 34713);
                    WriteLeU16(nef, 662, 0x0111); WriteLeU16(nef, 664, 4); WriteLeU32(nef, 666, 1); WriteLeU32(nef, 670, 6000);
                    WriteLeU16(nef, 674, 0x0117); WriteLeU16(nef, 676, 4); WriteLeU32(nef, 678, 1); WriteLeU32(nef, 682, (uint)t104BigHevc.Length);
                    Buffer.BlockCopy(t104TinyJpg, 0, nef, 2000, t104TinyJpg.Length);
                    Buffer.BlockCopy(t104SmallHevc, 0, nef, 4200, t104SmallHevc.Length);
                    Buffer.BlockCopy(t104BigHevc, 0, nef, 6000, t104BigHevc.Length);
                    File.WriteAllBytes(t104HdrNef, nef);
                }
                int t104OrientHi, t104WHi, t104HHi, t104BdHi;
                string t104TagHi;
                EmbeddedPreviewFormat t104FmtHi;
                bool t104HlgHi;
                byte[] t104PickHi = IngestThumbnailService.TryExtractNefEmbeddedPreview(
                    t104HdrNef, false, ThumbnailQualityTier.High,
                    out t104OrientHi, out t104TagHi, out t104FmtHi, out t104WHi, out t104HHi, out t104BdHi, out t104HlgHi);
                Assert(t104PickHi != null && t104FmtHi == EmbeddedPreviewFormat.HevcAnnexB
                    && t104WHi == 1620 && t104HHi == 1080 && t104BdHi == 10 && t104HlgHi && t104OrientHi == 8,
                    "HDR NEF High tier must pick 1620x1080 10-bit HLG HEVC preview over tiny IFD0 JPEG");

                int t104OrientMd, t104WMd, t104HMd, t104BdMd;
                string t104TagMd;
                EmbeddedPreviewFormat t104FmtMd;
                bool t104HlgMd;
                byte[] t104PickMd = IngestThumbnailService.TryExtractNefEmbeddedPreview(
                    t104HdrNef, false, ThumbnailQualityTier.Medium,
                    out t104OrientMd, out t104TagMd, out t104FmtMd, out t104WMd, out t104HMd, out t104BdMd, out t104HlgMd);
                Assert(t104PickMd != null && t104FmtMd == EmbeddedPreviewFormat.HevcAnnexB
                    && t104WMd == 320 && t104HMd == 212 && t104HlgMd,
                    "HDR NEF Medium/Low tier must pick compact 320x212 HEVC preview over tiny letterboxed IFD0 JPEG");

                int t104JpgOrient;
                string t104JpgTag;
                byte[] t104JpgOnly = IngestThumbnailService.TryExtractNefEmbeddedJpeg(t104HdrNef, false, ThumbnailQualityTier.High, out t104JpgOrient, out t104JpgTag);
                Assert(t104JpgOnly != null && t104JpgOnly.Length == t104TinyJpg.Length && t104JpgOrient == 8,
                    "TryExtractNefEmbeddedJpeg must remain JPEG-only backward compatible");

                // ---------------------------------------------------------
                // 105. First-Launch Portrait/1080p@125%/150% Clamping, Mixed-DPI Multi-Monitor & Live Rotation
                // ---------------------------------------------------------
                Console.WriteLine("[105] Testing First-Launch Portrait/Laptop Clamping, Mixed-DPI Restore & Live Rotation...");

                // 105a. Portrait laptop 1080x1920 @ 150% (720x1240 DIP): 1280x840 MainWindow must clamp cleanly inside width
                ScreenWorkAreaRect t105Portrait150 = new ScreenWorkAreaRect(0, 0, 720, 1240, true, 1.5, 1.5, 0, 0, 1080, 1860);
                ResolvedWindowBounds t105MainPort150 = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Portrait150, 0.94);
                Assert(t105MainPort150.UseManualLocation && t105MainPort150.WasClampedToWorkArea
                    && t105MainPort150.Width >= 600 && t105MainPort150.Width <= 720
                    && t105MainPort150.Height == 840
                    && t105MainPort150.Left >= 0 && t105MainPort150.Left + t105MainPort150.Width <= 720
                    && t105MainPort150.HasPixelPlacement && t105MainPort150.PixelWidth <= 1080 && t105MainPort150.PixelLeft >= 0,
                    "First-launch MainWindow on 1080p portrait @150% must fit strictly inside 720x1240 work area");

                // 105b. Ultra-narrow portrait 1080x1920 @ 200% (540x920 DIP, narrower than MinWidth=600)
                ScreenWorkAreaRect t105Portrait200 = new ScreenWorkAreaRect(0, 0, 540, 920, true, 2.0, 2.0, 0, 0, 1080, 1840);
                ResolvedWindowBounds t105MainPort200 = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Portrait200, 0.94);
                Assert(t105MainPort200.UseManualLocation && t105MainPort200.Width <= 540
                    && t105MainPort200.Left >= 0 && t105MainPort200.Left + t105MainPort200.Width <= 540
                    && t105MainPort200.HasPixelPlacement && t105MainPort200.PixelWidth <= 1080,
                    "First-launch window on 540-DIP-wide screen must soften below MinWidth so it never overflows monitor");

                // 105c. Common 14"/15" 1080p landscape @ 150% (1280x680 DIP) & 1080p @ 125% (1536x824) & 1366x768 @ 100% (1366x728)
                ScreenWorkAreaRect t105Laptop150 = new ScreenWorkAreaRect(0, 0, 1280, 680, true, 1.5, 1.5, 0, 0, 1920, 1020);
                ResolvedWindowBounds t105Main150 = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Laptop150, 0.94);
                Assert(t105Main150.UseManualLocation && t105Main150.WasClampedToWorkArea
                    && t105Main150.Width <= 1280 && t105Main150.Height <= 680 && t105Main150.Height >= 520
                    && t105Main150.Top >= 0 && t105Main150.Top + t105Main150.Height <= 680,
                    "First-launch MainWindow on 1080p@150% (1280x680) must clamp height so footer stays above taskbar");

                ScreenWorkAreaRect t105Laptop125 = new ScreenWorkAreaRect(0, 0, 1536, 824, true, 1.25, 1.25, 0, 0, 1920, 1030);
                ResolvedWindowBounds t105Main125 = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Laptop125, 0.94);
                Assert(t105Main125.Width == 1280 && t105Main125.Height <= 824 && t105Main125.Top + t105Main125.Height <= 824,
                    "First-launch MainWindow on 1080p@125% (1536x824) must preserve 1280 width and clamp height inside 824");

                ScreenWorkAreaRect t105Hd768 = new ScreenWorkAreaRect(0, 0, 1366, 728, true, 1.0, 1.0, 0, 0, 1366, 728);
                ResolvedWindowBounds t105Main768 = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Hd768, 0.94);
                Assert(t105Main768.Width == 1280 && t105Main768.Height <= 728 && t105Main768.Top + t105Main768.Height <= 728,
                    "First-launch MainWindow on 1366x768 must clamp height cleanly above taskbar");

                // 105d. Large 4K @ 200% (1920x1032 DIP): must preserve exact 1280x840 without unnecessary clamping
                ScreenWorkAreaRect t105Uhd200 = new ScreenWorkAreaRect(0, 0, 1920, 1032, true, 2.0, 2.0, 0, 0, 3840, 2064);
                ResolvedWindowBounds t105Main4k = WindowGeometryHelper.ResolveInitialBounds(1280, 840, 600, 520, t105Uhd200, 0.94);
                Assert(t105Main4k.Width == 1280 && t105Main4k.Height == 840 && !t105Main4k.WasClampedToWorkArea
                    && Math.Abs(t105Main4k.Left - 320) < 1.5 && Math.Abs(t105Main4k.Top - 96) < 1.5,
                    "Large 4K@200% monitor must keep exact default 1280x840 centered");

                // 105e. Mixed-DPI multi-monitor (200% 4K primary + LEFT 100% 1080p secondary): no overlap & no 50% shrink!
                List<ScreenWorkAreaRect> t105MixedDual = new List<ScreenWorkAreaRect>
                {
                    new ScreenWorkAreaRect(0, 0, 1920, 1032, true, 2.0, 2.0, 0, 0, 3840, 2064),
                    new ScreenWorkAreaRect(-1920, 0, 1920, 1040, false, 1.0, 1.0, -1920, 0, 1920, 1040)
                };
                WindowBoundsState t105SavedOnLeft100 = new WindowBoundsState
                {
                    Left = -1600, Top = 100, Width = 1280, Height = 840, Maximized = false,
                    SavedDpiScaleX = 1.0, SavedDpiScaleY = 1.0
                };
                ResolvedWindowBounds t105RestoredLeft = WindowGeometryHelper.ResolveMixedDpiRestoredBounds(
                    t105SavedOnLeft100, 600, 520, t105MixedDual, 2.0, 2.0);
                Assert(t105RestoredLeft.UseManualLocation && !t105RestoredLeft.WasRepositionedToPrimary
                    && Math.Abs(t105RestoredLeft.Width - 1280) < 0.5 && Math.Abs(t105RestoredLeft.Height - 840) < 0.5
                    && t105RestoredLeft.HasPixelPlacement
                    && t105RestoredLeft.PixelLeft == -1600 && t105RestoredLeft.PixelTop == 100
                    && t105RestoredLeft.PixelWidth == 1280 && t105RestoredLeft.PixelHeight == 840,
                    "Mixed-DPI restore on 100% left secondary next to 200% primary must preserve full 1280x840 without halving");

                // Unplugging 100% left secondary -> cleanly re-centers on 200% primary with exact 2x physical pixels
                List<ScreenWorkAreaRect> t105Primary200Only = new List<ScreenWorkAreaRect> { t105MixedDual[0] };
                ResolvedWindowBounds t105Unplugged200 = WindowGeometryHelper.ResolveMixedDpiRestoredBounds(
                    t105SavedOnLeft100, 600, 520, t105Primary200Only, 2.0, 2.0);
                Assert(t105Unplugged200.UseManualLocation && t105Unplugged200.WasRepositionedToPrimary
                    && Math.Abs(t105Unplugged200.Width - 1280) < 0.5 && Math.Abs(t105Unplugged200.Height - 840) < 0.5
                    && t105Unplugged200.PixelLeft >= 0 && t105Unplugged200.PixelWidth == 2560 && t105Unplugged200.PixelHeight == 1680,
                    "Unplugging 100% secondary must recenter on 200% primary at 1280x840 DIP (2560x1680 px)");

                // 105f. Live display rotation (landscape 1280x840 -> portrait 720x1240): clamps cleanly; already-visible stays untouched
                ResolvedWindowBounds t105LiveRotate = WindowGeometryHelper.ClampLiveBounds(
                    100, 80, 1280, 840, 600, 520, t105Portrait150);
                Assert(t105LiveRotate.WasClampedToWorkArea && t105LiveRotate.Width == 720 && t105LiveRotate.Height == 840
                    && t105LiveRotate.Left == 0 && t105LiveRotate.Top == 80,
                    "Live rotation to portrait must clamp overflowing window strictly inside 720x1240");
                ResolvedWindowBounds t105LiveNoop = WindowGeometryHelper.ClampLiveBounds(
                    20, 100, 680, 840, 600, 520, t105Portrait150);
                Assert(!t105LiveNoop.WasClampedToWorkArea,
                    "Already-visible window must not trigger unnecessary reposition on display event");

                // ---------------------------------------------------------
                // 106. TargetDirectoryVerifier Chunk-Level Progress, Live Speed Telemetry & Summary Throughput
                // ---------------------------------------------------------
                Console.WriteLine("[106] Testing TargetDirectoryVerifier Chunk-Level Speed Telemetry & Byte Progress...");
                string t106SrcDir = Path.Combine(testRoot, "t106_verify_speed_src");
                string t106DstDir = Path.Combine(testRoot, "t106_verify_speed_dst");
                string t106DstNefDir = Path.Combine(t106DstDir, "NEF");
                Directory.CreateDirectory(t106SrcDir);
                Directory.CreateDirectory(t106DstNefDir);

                byte[] t106Payload = new byte[10 * 1024 * 1024]; // 10 MB file -> multi-chunk SHA-256 read
                for (int bi = 0; bi < t106Payload.Length; bi += 4096)
                    t106Payload[bi] = (byte)((bi / 4096) & 0xFF);
                string t106SrcFile = Path.Combine(t106SrcDir, "DSC_9001.NEF");
                string t106DstFile = Path.Combine(t106DstNefDir, "DSC_9001.NEF");
                File.WriteAllBytes(t106SrcFile, t106Payload);
                File.WriteAllBytes(t106DstFile, t106Payload);

                MediaItem t106Item = new MediaItem
                {
                    SourcePath = t106SrcFile,
                    FileName = "DSC_9001.NEF",
                    Category = MediaCategories.NEF,
                    SizeBytes = t106Payload.Length
                };
                List<TargetVerifyProgress> t106Snaps = new List<TargetVerifyProgress>();
                TargetVerifySummary t106Sum = TargetDirectoryVerifier.Verify(
                    new List<MediaItem> { t106Item },
                    t106DstDir,
                    new IngestRules(),
                    TargetVerifyMode.DeepSha256,
                    CancellationToken.None,
                    delegate(TargetVerifyProgress vp) { t106Snaps.Add(vp); });

                Assert(t106Sum.MatchedCount == 1 && t106Sum.MissingCount == 0 && t106Sum.ConflictCount == 0
                    && t106Sum.TotalBytes == t106Payload.Length
                    && t106Sum.TotalIoBytesRead >= (long)t106Payload.Length * 2L
                    && t106Sum.AverageSpeedBytesPerSec > 0.0
                    && t106Snaps.Count >= 1
                    && t106Snaps[t106Snaps.Count - 1].BytesProcessed == t106Payload.Length
                    && t106Snaps[t106Snaps.Count - 1].OverallPercent >= 99.9
                    && t106Snaps[t106Snaps.Count - 1].IoBytesRead >= (long)t106Payload.Length * 2L,
                    "Deep SHA-256 verification must track real chunk-level I/O bytes, byte-weighted progress, and average throughput");

                double t106PrevPct = -1.0;
                for (int si = 0; si < t106Snaps.Count; si++)
                {
                    Assert(t106Snaps[si].OverallPercent >= t106PrevPct - 0.01 && t106Snaps[si].OverallPercent <= 100.01,
                        "TargetVerifyProgress.OverallPercent must stay monotonically within [0, 100]");
                    t106PrevPct = t106Snaps[si].OverallPercent;
                }

                string t106FmtDeep = TargetDirectoryVerifier.FormatLiveTelemetryText(new TargetVerifyProgress
                {
                    Mode = TargetVerifyMode.DeepSha256,
                    OverallPercent = 64.2,
                    SpeedBytesPerSec = 486.5 * 1024 * 1024,
                    EstimatedRemainingSeconds = 18.0
                });
                Assert(t106FmtDeep.Contains("64.2%") && t106FmtDeep.Contains("MB/s") && t106FmtDeep.Contains("剩 0:18"),
                    "Deep live telemetry format mismatch: " + t106FmtDeep);

                string t106FmtLong = TargetDirectoryVerifier.FormatLiveTelemetryText(new TargetVerifyProgress
                {
                    Mode = TargetVerifyMode.DeepSha256,
                    OverallPercent = 12.5,
                    SpeedBytesPerSec = 120.0 * 1024 * 1024,
                    EstimatedRemainingSeconds = 3900.0
                });
                Assert(t106FmtLong.Contains("12.5%") && t106FmtLong.Contains("剩 1h05m"),
                    "Long ETA telemetry format mismatch: " + t106FmtLong);

                string t106FmtQuick = TargetDirectoryVerifier.FormatLiveTelemetryText(new TargetVerifyProgress
                {
                    Mode = TargetVerifyMode.Quick,
                    OverallPercent = 42.0,
                    SpeedBytesPerSec = 18.4 * 1024 * 1024,
                    EstimatedRemainingSeconds = 12.0
                });
                Assert(t106FmtQuick.Contains("42.0%") && t106FmtQuick.Contains("MB/s") && !t106FmtQuick.Contains("剩 "),
                    "Quick mode telemetry must show % and speed without noisy ETA: " + t106FmtQuick);

                string t106FmtInit = TargetDirectoryVerifier.FormatLiveTelemetryText(new TargetVerifyProgress
                {
                    Mode = TargetVerifyMode.DeepSha256,
                    OverallPercent = 0.0,
                    SpeedBytesPerSec = 0.0
                });
                Assert(t106FmtInit == "0.0%", "Initial zero-speed telemetry must format cleanly as 0.0%, got: " + t106FmtInit);

                // ---------------------------------------------------------
                // 107. Camera HDR HIF/HEIF (HLG=18 / PQ=16) In-Memory nclx Neutralization & Tone Mapping
                // ---------------------------------------------------------
                Console.WriteLine("[107] Testing HDR HIF/HEIF ISO-BMFF nclx Patching, mdat Safety & HLG/PQ Tone Mapping...");

                // Build minimal valid ISO-BMFF ftyp + meta(iprp(ipco(colr nclx))) + mdat containing fake 'colr'+'nclx' payload
                Func<ushort, ushort, ushort, byte, byte[]> buildMockHeif = delegate(ushort prim, ushort trans, ushort mat, byte fullRangeByte)
                {
                    byte[] ftyp = new byte[] {
                        0, 0, 0, 20, (byte)'f', (byte)'t', (byte)'y', (byte)'p',
                        (byte)'m', (byte)'i', (byte)'f', (byte)'1', 0, 0, 0, 0,
                        (byte)'h', (byte)'e', (byte)'i', (byte)'c'
                    };
                    byte[] colr = new byte[] {
                        0, 0, 0, 19, (byte)'c', (byte)'o', (byte)'l', (byte)'r',
                        (byte)'n', (byte)'c', (byte)'l', (byte)'x',
                        (byte)(prim >> 8), (byte)(prim & 0xFF),
                        (byte)(trans >> 8), (byte)(trans & 0xFF),
                        (byte)(mat >> 8), (byte)(mat & 0xFF),
                        fullRangeByte
                    };
                    byte[] ipco = new byte[8 + colr.Length];
                    ipco[3] = (byte)ipco.Length;
                    ipco[4] = (byte)'i'; ipco[5] = (byte)'p'; ipco[6] = (byte)'c'; ipco[7] = (byte)'o';
                    Buffer.BlockCopy(colr, 0, ipco, 8, colr.Length);

                    byte[] iprp = new byte[8 + ipco.Length];
                    iprp[3] = (byte)iprp.Length;
                    iprp[4] = (byte)'i'; iprp[5] = (byte)'p'; iprp[6] = (byte)'r'; iprp[7] = (byte)'p';
                    Buffer.BlockCopy(ipco, 0, iprp, 8, ipco.Length);

                    byte[] meta = new byte[12 + iprp.Length]; // FullBox: 8 header + 4 version/flags
                    meta[3] = (byte)meta.Length;
                    meta[4] = (byte)'m'; meta[5] = (byte)'e'; meta[6] = (byte)'t'; meta[7] = (byte)'a';
                    Buffer.BlockCopy(iprp, 0, meta, 12, iprp.Length);

                    // mdat deliberately carries a decoy 'colr'+'nclx' with HLG=18 to confirm parser NEVER touches mdat!
                    byte[] decoy = new byte[] {
                        0, 0, 0, 19, (byte)'c', (byte)'o', (byte)'l', (byte)'r',
                        (byte)'n', (byte)'c', (byte)'l', (byte)'x', 0, 9, 0, 18, 0, 9, 0x80
                    };
                    byte[] mdat = new byte[8 + decoy.Length];
                    mdat[3] = (byte)mdat.Length;
                    mdat[4] = (byte)'m'; mdat[5] = (byte)'d'; mdat[6] = (byte)'a'; mdat[7] = (byte)'t';
                    Buffer.BlockCopy(decoy, 0, mdat, 8, decoy.Length);

                    byte[] all = new byte[ftyp.Length + meta.Length + mdat.Length];
                    int p = 0;
                    Buffer.BlockCopy(ftyp, 0, all, p, ftyp.Length); p += ftyp.Length;
                    Buffer.BlockCopy(meta, 0, all, p, meta.Length); p += meta.Length;
                    Buffer.BlockCopy(mdat, 0, all, p, mdat.Length);
                    return all;
                };

                // 107a. Nikon HLG HIF (primaries=9, transfer=18, matrix=9, fullRange=0x80)
                byte[] t107Hlg = buildMockHeif(9, 18, 9, 0x80);
                byte[] t107Patched;
                HeifHdrTransferKind t107Kind;
                int t107Prim, t107Mat;
                bool t107DidPatch = IngestThumbnailService.TryPatchHeifHdrNclxInMemory(
                    t107Hlg, out t107Patched, out t107Kind, out t107Prim, out t107Mat);
                Assert(t107DidPatch && t107Patched != null && t107Patched.Length == t107Hlg.Length
                    && t107Kind == HeifHdrTransferKind.Hlg && t107Prim == 9 && t107Mat == 9,
                    "HLG HIF must be detected and patched in-memory with identical byte length");
                // Original array must stay 100% untouched (non-destructive)
                Assert(t107Hlg[20 + 12 + 8 + 8 + 15] == 18 && t107Patched[20 + 12 + 8 + 8 + 15] == 1
                    && t107Patched[20 + 12 + 8 + 8 + 13] == 1
                    && t107Patched[20 + 12 + 8 + 8 + 17] == 9
                    && t107Patched[20 + 12 + 8 + 8 + 18] == 0x80,
                    "Patched HLG nclx must rewrite primaries/transfer to 1/1 while preserving BT.2020 matrix=9 & fullRange=0x80");
                // Decoy bytes inside mdat must remain 100% untouched!
                int t107MdatDecoyTransferIdx = t107Patched.Length - 4;
                Assert(t107Patched[t107MdatDecoyTransferIdx] == 18,
                    "ISO-BMFF colr patcher must NEVER modify bytes inside mdat payload");

                // 107b. Canon PQ HIF (primaries=9, transfer=16, matrix=9)
                byte[] t107Pq = buildMockHeif(9, 16, 9, 0x80);
                byte[] t107PqPatched;
                HeifHdrTransferKind t107PqKind;
                int t107PqPrim, t107PqMat;
                Assert(IngestThumbnailService.TryPatchHeifHdrNclxInMemory(t107Pq, out t107PqPatched, out t107PqKind, out t107PqPrim, out t107PqMat)
                    && t107PqKind == HeifHdrTransferKind.Pq && t107PqPrim == 9 && t107PqMat == 9,
                    "PQ HIF (transfer=16) must be detected and patched cleanly");

                // 107c. Standard SDR HEIC (primaries=12 Display P3, transfer=13 sRGB, matrix=6) must NOT be patched even with decoy mdat
                byte[] t107Sdr = buildMockHeif(12, 13, 6, 0x80);
                byte[] t107SdrPatched;
                HeifHdrTransferKind t107SdrKind;
                int t107SdrPrim, t107SdrMat;
                Assert(!IngestThumbnailService.TryPatchHeifHdrNclxInMemory(t107Sdr, out t107SdrPatched, out t107SdrKind, out t107SdrPrim, out t107SdrMat)
                    && t107SdrPatched == null && t107SdrKind == HeifHdrTransferKind.None,
                    "Standard SDR HEIC must pass through untouched without false-positive detection from mdat");

                // 107d. Full-range HLG (6.4x) & PQ tone-mappers preserve monotonic highlights without black crush or 255 blowup
                byte[] t107Ramp = new byte[4 * 4]; // 4 pixels: dark(40), mid(100), bright(180), peak(240)
                byte[] t107Vals = new byte[] { 40, 100, 180, 240 };
                for (int ri = 0; ri < 4; ri++)
                {
                    t107Ramp[ri * 4 + 0] = t107Vals[ri];
                    t107Ramp[ri * 4 + 1] = t107Vals[ri];
                    t107Ramp[ri * 4 + 2] = t107Vals[ri];
                    t107Ramp[ri * 4 + 3] = 255;
                }
                System.Windows.Media.Imaging.BitmapSource t107SrcBmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    4, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, t107Ramp, 16);
                t107SrcBmp.Freeze();

                System.Windows.Media.Imaging.BitmapSource t107HlgOut = IngestThumbnailService.ApplyHlgToSrgbToneMap(t107SrcBmp, 6.4f, true, 0.72f);
                byte[] t107HlgPx = new byte[16];
                t107HlgOut.CopyPixels(t107HlgPx, 16, 0);
                Assert(t107HlgPx[0] > 10 && t107HlgPx[4] > t107HlgPx[0] && t107HlgPx[8] > t107HlgPx[4]
                    && t107HlgPx[12] > t107HlgPx[8] && t107HlgPx[12] < 255,
                    "Full-range HLG 6.4x tone mapper must map dark->mid->bright->peak monotonically without clipping peak to 255");

                System.Windows.Media.Imaging.BitmapSource t107PqOut = IngestThumbnailService.ApplyPqToSrgbToneMap(t107SrcBmp, true);
                byte[] t107PqPx = new byte[16];
                t107PqOut.CopyPixels(t107PqPx, 16, 0);
                Assert(t107PqPx[4] > t107PqPx[0] && t107PqPx[8] > t107PqPx[4] && t107PqPx[12] >= t107PqPx[8],
                    "PQ tone mapper must map luminance monotonically into sRGB");

                // ---------------------------------------------------------
                // 108. Cross-Folder & Cross-Card Video RAW <-> Proxy Pairing + Anti-Hijack Guards
                // ---------------------------------------------------------
                Console.WriteLine("[108] Testing Cross-Folder & Cross-Card Video RAW <-> Proxy Pairing & Anti-Hijack Guards...");
                string t108Root = Path.Combine(testRoot, "cross_proxy_test");
                string t108RawDir = Path.Combine(t108Root, "NRAW");
                string t108Mp4Dir = Path.Combine(t108Root, "MP4");
                string t108R3dRdc = Path.Combine(t108Root, "R3D_Clips", "A001_C001.RDC");
                string t108ProxyDir = Path.Combine(t108Root, "Proxy");
                string t108SubDir = Path.Combine(t108Root, "Sub");
                string t108UnrelDir = Path.Combine(t108Root, "OtherShoot");
                string t108Day1Raw = Path.Combine(t108Root, "Day1", "RAW");
                string t108Day1Prx = Path.Combine(t108Root, "Day1", "Proxy");
                string t108Day2Raw = Path.Combine(t108Root, "Day2", "RAW");
                string t108Day2Prx = Path.Combine(t108Root, "Day2", "Proxy");
                Directory.CreateDirectory(t108RawDir);
                Directory.CreateDirectory(t108Mp4Dir);
                Directory.CreateDirectory(t108R3dRdc);
                Directory.CreateDirectory(t108ProxyDir);
                Directory.CreateDirectory(t108SubDir);
                Directory.CreateDirectory(t108UnrelDir);
                Directory.CreateDirectory(t108Day1Raw);
                Directory.CreateDirectory(t108Day1Prx);
                Directory.CreateDirectory(t108Day2Raw);
                Directory.CreateDirectory(t108Day2Prx);

                DateTime t108BaseTime = new DateTime(2026, 8, 10, 14, 0, 0);
                // 108a. Sibling folders: NRAW\DSC_0001.NEV + MP4\DSC_0001.MP4 (same shoot time) + WAV voice memo
                string t108Nev1 = Path.Combine(t108RawDir, "DSC_0001.NEV");
                string t108Mp41 = Path.Combine(t108Mp4Dir, "DSC_0001.MP4");
                string t108Wav1 = Path.Combine(t108RawDir, "DSC_0001.WAV");
                File.WriteAllBytes(t108Nev1, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108Mp41, MakeSyntheticMov("avc1", false, true));
                File.WriteAllBytes(t108Wav1, Encoding.ASCII.GetBytes("RIFF1234WAVEvoice"));
                File.SetLastWriteTime(t108Nev1, t108BaseTime);
                File.SetLastWriteTime(t108Mp41, t108BaseTime.AddSeconds(2));
                File.SetLastWriteTime(t108Wav1, t108BaseTime.AddSeconds(3));

                // 108b. Distant R3D .RDC + top-level Proxy\ folder (even with shifted mtime from later copy!)
                string t108R3d1 = Path.Combine(t108R3dRdc, "A001_C001_001.R3D");
                string t108R3dPrx = Path.Combine(t108ProxyDir, "A001_C001_001.MP4");
                File.WriteAllBytes(t108R3d1, Encoding.ASCII.GetBytes("RED2" + new string('R', 512)));
                File.WriteAllBytes(t108R3dPrx, MakeSyntheticMov("avc1", false, false));
                File.SetLastWriteTime(t108R3d1, t108BaseTime.AddHours(-24));
                File.SetLastWriteTime(t108R3dPrx, t108BaseTime.AddHours(48));

                // 108c. _Proxy suffix clip in nested Sub\ folder
                string t108Nev2 = Path.Combine(t108RawDir, "CLIP_002.NEV");
                string t108Prx2 = Path.Combine(t108SubDir, "CLIP_002_Proxy.MP4");
                File.WriteAllBytes(t108Nev2, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108Prx2, MakeSyntheticMov("avc1", false, false));
                File.SetLastWriteTime(t108Nev2, t108BaseTime);
                File.SetLastWriteTime(t108Prx2, t108BaseTime.AddHours(1));

                // 108d. Negative anti-hijack guard: unclaimed RAW at 14:00 + unrelated MP4 in non-proxy folder 5 hours later
                string t108SoloNev = Path.Combine(t108RawDir, "SOLO_009.NEV");
                string t108UnrelMp4 = Path.Combine(t108UnrelDir, "SOLO_009.MP4");
                File.WriteAllBytes(t108SoloNev, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108UnrelMp4, MakeSyntheticMov("avc1", false, false));
                File.SetLastWriteTime(t108SoloNev, t108BaseTime);
                File.SetLastWriteTime(t108UnrelMp4, t108BaseTime.AddHours(5));

                // 108e. Two shoots with colliding stem under same root (Day1 vs Day2) -> must pair within same ancestor!
                string t108D1Nev = Path.Combine(t108Day1Raw, "COLLIDE_01.NEV");
                string t108D1Prx = Path.Combine(t108Day1Prx, "COLLIDE_01.MP4");
                string t108D2Nev = Path.Combine(t108Day2Raw, "COLLIDE_01.NEV");
                string t108D2Prx = Path.Combine(t108Day2Prx, "COLLIDE_01.MP4");
                File.WriteAllBytes(t108D1Nev, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108D1Prx, MakeSyntheticMov("avc1", false, false));
                File.WriteAllBytes(t108D2Nev, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108D2Prx, MakeSyntheticMov("avc1", false, false));
                File.SetLastWriteTime(t108D1Nev, t108BaseTime);
                File.SetLastWriteTime(t108D1Prx, t108BaseTime);
                File.SetLastWriteTime(t108D2Nev, t108BaseTime);
                File.SetLastWriteTime(t108D2Prx, t108BaseTime);

                IngestRules t108Rules = new IngestRules { SeparateNevProxy = true, SeparateR3dProxy = true };
                ScanResult t108Scan = MediaScanner.Scan(t108Root, t108Rules, CancellationToken.None);

                MediaItem t108ItemNev1 = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108Nev1, StringComparison.OrdinalIgnoreCase));
                MediaItem t108ItemMp41 = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108Mp41, StringComparison.OrdinalIgnoreCase));
                Assert(t108ItemMp41.Category == MediaCategories.NEV && t108ItemMp41.Subcategory == "Proxy"
                    && t108ItemMp41.TargetRelativePathPreview == Path.Combine("NEV", Path.Combine("Proxy", "DSC_0001.MP4"))
                    && string.Equals(t108ItemMp41.PairedMediaGroupKey, t108Nev1, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t108ItemNev1.PairedProxyPath, t108Mp41, StringComparison.OrdinalIgnoreCase),
                    "Sibling-folder MP4 must be recognized as NEV Proxy with PairedMediaGroupKey and PairedProxyPath");
                Assert(t108ItemNev1.HasVoiceMemo && !t108ItemMp41.HasVoiceMemo,
                    "WAV voice memo must bind to primary NEV RAW rather than paired Proxy MP4");

                MediaItem t108ItemR3dPrx = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108R3dPrx, StringComparison.OrdinalIgnoreCase));
                Assert(t108ItemR3dPrx.Category == MediaCategories.R3D && t108ItemR3dPrx.Subcategory == "Proxy"
                    && t108ItemR3dPrx.TargetRelativePathPreview == Path.Combine("R3D", Path.Combine("Proxy", "A001_C001_001.MP4")),
                    "Proxy-folder MP4 must pair with distant R3D .RDC clip even when mtime shifted");

                MediaItem t108ItemPrx2 = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108Prx2, StringComparison.OrdinalIgnoreCase));
                Assert(t108ItemPrx2.Category == MediaCategories.NEV && t108ItemPrx2.Subcategory == "Proxy"
                    && string.Equals(t108ItemPrx2.PairedRawName, "CLIP_002", StringComparison.OrdinalIgnoreCase),
                    "CLIP_002_Proxy.MP4 in Sub\\ must pair with NRAW\\CLIP_002.NEV");

                MediaItem t108ItemUnrel = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108UnrelMp4, StringComparison.OrdinalIgnoreCase));
                Assert(t108ItemUnrel.Category == MediaCategories.H264 && t108ItemUnrel.Subcategory == "Video",
                    "Unrelated MP4 in non-proxy folder 5 hours apart must remain standalone H264 Video");

                MediaItem t108ItemD1Prx = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108D1Prx, StringComparison.OrdinalIgnoreCase));
                MediaItem t108ItemD2Prx = t108Scan.Items.First(x => string.Equals(x.SourcePath, t108D2Prx, StringComparison.OrdinalIgnoreCase));
                Assert(string.Equals(t108ItemD1Prx.PairedMediaGroupKey, t108D1Nev, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t108ItemD2Prx.PairedMediaGroupKey, t108D2Nev, StringComparison.OrdinalIgnoreCase),
                    "Colliding-stem shoots (Day1 vs Day2) must pair within their closest shared ancestor without crossing over");

                // 108f. Cross-card / Multi-source ScanMultiple (Slot 1 CFexpress RAW + Slot 2 SD Proxy)
                string t108CardA = Path.Combine(testRoot, "dual_slot_cardA");
                string t108CardB = Path.Combine(testRoot, "dual_slot_cardB");
                Directory.CreateDirectory(Path.Combine(t108CardA, "DCIM", "100NCZ_8"));
                Directory.CreateDirectory(Path.Combine(t108CardB, "DCIM", "100NCZ_8"));
                string t108SlotRaw = Path.Combine(t108CardA, "DCIM", "100NCZ_8", "DSC_5001.NEV");
                string t108SlotPrx = Path.Combine(t108CardB, "DCIM", "100NCZ_8", "DSC_5001.MP4");
                File.WriteAllBytes(t108SlotRaw, MakeSyntheticMov("nraw", false, false));
                File.WriteAllBytes(t108SlotPrx, MakeSyntheticMov("avc1", false, false));
                File.SetLastWriteTime(t108SlotRaw, t108BaseTime);
                File.SetLastWriteTime(t108SlotPrx, t108BaseTime.AddSeconds(1));

                List<IngestSourceEntry> t108Sources = IngestSourceEntry.BuildEntries(new string[] { t108CardA, t108CardB }, null);
                MultiScanResult t108Multi = MediaScanner.ScanMultiple(t108Sources, t108Rules, CancellationToken.None, null);
                MediaItem t108MultiPrx = t108Multi.Merged.Items.First(x => string.Equals(x.SourcePath, t108SlotPrx, StringComparison.OrdinalIgnoreCase));
                Assert(t108MultiPrx.Category == MediaCategories.NEV && t108MultiPrx.Subcategory == "Proxy"
                    && t108MultiPrx.TargetRelativePathPreview == Path.Combine("NEV", Path.Combine("Proxy", "DSC_5001.MP4"))
                    && t108Multi.Merged.Stats[MediaCategories.NEV].Count == 2
                    && t108Multi.Merged.Stats[MediaCategories.H264].Count == 0,
                    "Dual-slot ScanMultiple must reconcile cross-card MP4 into NEV Proxy and rebuild merged category stats");

                // 108g. Metadata contradiction guards (different CameraModel or different DurationSeconds must NEVER pair)
                MediaItem t108GuardRaw = new MediaItem
                {
                    SourcePath = @"D:\RAW\CLIP_777.NEV", FileName = "CLIP_777.NEV",
                    Category = MediaCategories.NEV, Subcategory = "RAW",
                    CameraModel = "NIKON Z 8", DurationSeconds = 12.0, ShootTime = t108BaseTime, SizeBytes = 500L * 1024 * 1024
                };
                MediaItem t108GuardDiffCam = new MediaItem
                {
                    SourcePath = @"D:\Proxy\CLIP_777.MP4", FileName = "CLIP_777.MP4",
                    Category = MediaCategories.H264, Subcategory = "Video",
                    CameraModel = "NIKON Z 9", DurationSeconds = 12.0, ShootTime = t108BaseTime, SizeBytes = 20L * 1024 * 1024
                };
                int t108GuardCamProm = MediaScanner.LinkVideoProxiesToRaws(new List<MediaItem> { t108GuardRaw, t108GuardDiffCam });
                Assert(t108GuardCamProm == 0 && t108GuardDiffCam.Category == MediaCategories.H264,
                    "Different CameraModel must block cross-folder RAW-Proxy pairing even inside Proxy\\ folder");

                MediaItem t108GuardDiffDur = new MediaItem
                {
                    SourcePath = @"D:\Proxy\CLIP_777.MP4", FileName = "CLIP_777.MP4",
                    Category = MediaCategories.H264, Subcategory = "Video",
                    CameraModel = "NIKON Z 8", DurationSeconds = 48.0, ShootTime = t108BaseTime, SizeBytes = 20L * 1024 * 1024
                };
                int t108GuardDurProm = MediaScanner.LinkVideoProxiesToRaws(new List<MediaItem> { t108GuardRaw, t108GuardDiffDur });
                Assert(t108GuardDurProm == 0 && t108GuardDiffDur.Category == MediaCategories.H264,
                    "Mismatched DurationSeconds (12s vs 48s) must block cross-folder RAW-Proxy pairing");

                // ---------------------------------------------------------
                // 109. Nikon Pixel Shift Badges, Opt-In NX Studio Bridge, SafeCopier Tracking & History Probe
                // ---------------------------------------------------------
                Console.WriteLine("[109] Testing Opt-In NX Studio Bridge, SafeCopier PixelShift Tracking & History Probe...");

                // 109a. Strict opt-in path resolution: empty/UNC/non-exe/missing must ALWAYS return null
                Assert(NxStudioBridge.ResolveConfiguredExePath("") == null
                    && NxStudioBridge.ResolveConfiguredExePath("   ") == null
                    && NxStudioBridge.ResolveConfiguredExePath(@"\\server\share\NXStudio.exe") == null
                    && NxStudioBridge.ResolveConfiguredExePath(Path.Combine(testRoot, "missing_nxstudio.exe")) == null,
                    "NxStudioBridge must strictly return null when user has not configured a valid local .exe");

                string t109FakeBat = Path.Combine(testRoot, "FakeNxStudio.bat");
                string t109FakeExe = Path.Combine(testRoot, "FakeNxStudio.exe");
                File.WriteAllText(t109FakeBat, "@echo off");
                File.WriteAllBytes(t109FakeExe, new byte[] { 0x4D, 0x5A, 0x90, 0x00 });
                Assert(NxStudioBridge.ResolveConfiguredExePath(t109FakeBat) == null,
                    "Non-.exe path must be rejected by NxStudioBridge");
                Assert(string.Equals(NxStudioBridge.ResolveConfiguredExePath("\"" + t109FakeExe + "\""), t109FakeExe, StringComparison.OrdinalIgnoreCase),
                    "Quoted valid local .exe path must resolve cleanly");
                Assert(string.Equals(
                        NxStudioBridge.ExtractExePathFromCommandLine("\"C:\\Program Files\\Nikon\\NXStudio\\NXStudio.exe\" \"%1\""),
                        @"C:\Program Files\Nikon\NXStudio\NXStudio.exe",
                        StringComparison.OrdinalIgnoreCase),
                    "ExtractExePathFromCommandLine must parse quoted registry open command");

                // 109b. MediaItem PixelShift / FocusShift / Proxy badge routing properties
                MediaItem t109PsItem = new MediaItem { Category = MediaCategories.NEF, Subcategory = "PixelShift" };
                MediaItem t109FsItem = new MediaItem { Category = MediaCategories.NEF, Subcategory = "FocusShift" };
                MediaItem t109PrxItem = new MediaItem { Category = MediaCategories.NEV, Subcategory = "Proxy" };
                Assert(t109PsItem.IsPixelShift && !t109PsItem.IsFocusShift && t109PsItem.HasSpecialTag && !t109PsItem.HasNonPixelShiftSpecialTag,
                    "PixelShift NEF must route to official Nikon PIXEL icon badge");
                Assert(!t109FsItem.IsPixelShift && t109FsItem.IsFocusShift && t109FsItem.HasSpecialTag && t109FsItem.HasNonPixelShiftSpecialTag
                    && !t109PrxItem.IsPixelShift && !t109PrxItem.IsFocusShift && t109PrxItem.IsProxyClip && t109PrxItem.HasNonPixelShiftSpecialTag,
                    "FocusShift and Proxy must expose IsFocusShift / IsProxyClip for unified official vector badges");

                // 109c. IngestSettings.NxStudioExePath default, persistence, and reset semantics
                string t109SettingsPath = Path.Combine(testRoot, "t109_settings.json");
                File.WriteAllText(t109SettingsPath, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings t109Loaded = PuddingIngest.Core.SettingsStore.LoadFromFile(t109SettingsPath);
                Assert(string.IsNullOrEmpty(t109Loaded.NxStudioExePath),
                    "Legacy settings missing NxStudioExePath must default to empty string (opt-in off)");
                t109Loaded.NxStudioExePath = t109FakeExe;
                PuddingIngest.Core.SettingsStore.SaveToFile(t109Loaded, t109SettingsPath);
                IngestSettings t109Roundtrip = PuddingIngest.Core.SettingsStore.LoadFromFile(t109SettingsPath);
                Assert(string.Equals(t109Roundtrip.NxStudioExePath, t109FakeExe, StringComparison.OrdinalIgnoreCase),
                    "NxStudioExePath must persist across SettingsStore save/load");
                t109Roundtrip.ResetAppearanceToDefaults();
                Assert(string.Equals(t109Roundtrip.NxStudioExePath, t109FakeExe, StringComparison.OrdinalIgnoreCase),
                    "ResetAppearanceToDefaults must preserve user-linked NxStudioExePath");
                Assert(string.IsNullOrEmpty(IngestSettings.ResetAllToDefaults().NxStudioExePath),
                    "ResetAllToDefaults must clear NxStudioExePath back to empty");

                // 109d. SafeCopier tracks CopiedPixelShiftPaths accurately + HistoryStore + HistoryPathProbeSession
                string t109Src = Path.Combine(testRoot, "t109_ps_src");
                string t109Dst = Path.Combine(testRoot, "t109_ps_dst");
                Directory.CreateDirectory(t109Src);
                string[] t109Names = new string[] { "PS_0001.NEF", "PS_0002.NEF", "PS_0010.NEF", "PS_0011.NEF", "STD_0099.NEF" };
                for (int i = 0; i < t109Names.Length; i++)
                    File.WriteAllBytes(Path.Combine(t109Src, t109Names[i]), new byte[] { 0x49, 0x49, 0x2A, 0x00, (byte)(i + 1), 0x11, 0x22, 0x33 });

                List<MediaItem> t109Batch = new List<MediaItem>
                {
                    new MediaItem { SourcePath = Path.Combine(t109Src, "PS_0001.NEF"), FileName = "PS_0001.NEF", SizeBytes = 8, Category = MediaCategories.NEF, Subcategory = "PixelShift", GroupId = "PS_0001_2P", IsSelected = true },
                    new MediaItem { SourcePath = Path.Combine(t109Src, "PS_0002.NEF"), FileName = "PS_0002.NEF", SizeBytes = 8, Category = MediaCategories.NEF, Subcategory = "PixelShift", GroupId = "PS_0001_2P", IsSelected = true },
                    new MediaItem { SourcePath = Path.Combine(t109Src, "PS_0010.NEF"), FileName = "PS_0010.NEF", SizeBytes = 8, Category = MediaCategories.NEF, Subcategory = "PixelShift", GroupId = "PS_0010_2P", IsSelected = true },
                    new MediaItem { SourcePath = Path.Combine(t109Src, "PS_0011.NEF"), FileName = "PS_0011.NEF", SizeBytes = 8, Category = MediaCategories.NEF, Subcategory = "PixelShift", GroupId = "PS_0010_2P", IsSelected = true },
                    new MediaItem { SourcePath = Path.Combine(t109Src, "STD_0099.NEF"), FileName = "STD_0099.NEF", SizeBytes = 8, Category = MediaCategories.NEF, Subcategory = "Standard", IsSelected = true }
                };
                IngestRules t109Rules = new IngestRules { GroupPixelShift = true };
                SafeCopier t109Copier = new SafeCopier();
                CopyExecutionResult t109CopyRes = t109Copier.Execute(t109Batch, t109Dst, null, "copy", "strict", false, t109Rules, CancellationToken.None, null, null);
                Assert(t109CopyRes.Succeeded && t109CopyRes.CopiedPixelShiftPaths.Count == 4,
                    "SafeCopier must track exactly the 4 copied PixelShift NEFs and exclude normal NEF");

                string t109CommonDir = NxStudioBridge.ComputePixelShiftArchiveDir(t109CopyRes.CopiedPixelShiftPaths);
                string t109ExpectedPsRoot = Path.Combine(t109Dst, Path.Combine("NEF", "PixelShift"));
                Assert(string.Equals(t109CommonDir, t109ExpectedPsRoot, StringComparison.OrdinalIgnoreCase),
                    "Common PixelShift archive dir across 2 sequences must resolve to NEF\\PixelShift, got: " + t109CommonDir);

                string t109LaunchTarget = NxStudioBridge.ResolvePixelShiftLaunchTarget(t109CopyRes.CopiedPixelShiftPaths, t109Dst);
                Assert(t109LaunchTarget.EndsWith("PS_0001.NEF", StringComparison.OrdinalIgnoreCase) && File.Exists(t109LaunchTarget),
                    "ResolvePixelShiftLaunchTarget must pick deterministic first existing PixelShift NEF");

                // Persist to history and verify probe finds it (both recorded metadata AND legacy 0-count NEF\PixelShift fallback)
                string t109HistPath = Path.Combine(testRoot, "t109_history.json");
                string t109HistErr;
                Assert(IngestHistoryStore.RecordBatchArchiveToFile(
                    t109HistPath, t109Batch, t109Dst, "", "copy",
                    new TransferHistoryMetadata
                    {
                        SourceDir = t109Src,
                        SuccessCount = 5,
                        PixelShiftCount = t109CopyRes.CopiedPixelShiftPaths.Count,
                        PixelShiftTargetDir = t109CommonDir,
                        PixelShiftSampleFile = t109LaunchTarget
                    },
                    out t109HistErr),
                    "History record with PixelShift metadata must save cleanly");

                List<CardArchiveRecord> t109Recs = IngestHistoryStore.LoadAllRecordsFromFile(t109HistPath);
                Assert(t109Recs.Count == 1 && t109Recs[0].PixelShiftCount == 4
                    && string.Equals(t109Recs[0].PixelShiftTargetDir, t109ExpectedPsRoot, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(t109Recs[0].PixelShiftSampleFile, t109LaunchTarget, StringComparison.OrdinalIgnoreCase),
                    "History record must persist PixelShiftCount, PixelShiftTargetDir, and PixelShiftSampleFile");

                HistoryPathProbeSession t109ProbeSess = new HistoryPathProbeSession();
                HistoryRecordProbeResult t109ProbeRes = t109ProbeSess.ProbeRecord(t109Recs[0], false, true, CancellationToken.None);
                Assert(t109ProbeRes.OnDiskPixelShiftCount == 4
                    && string.Equals(t109ProbeRes.PixelShiftLaunchTarget, t109LaunchTarget, StringComparison.OrdinalIgnoreCase),
                    "HistoryPathProbeSession must verify live PixelShift launch target on disk");

                // Legacy history record (PixelShiftCount==0, empty PixelShiftTargetDir) still auto-detects NEF\PixelShift\ on disk
                CardArchiveRecord t109LegacyRec = new CardArchiveRecord { TargetProjectDir = t109Dst, PixelShiftCount = 0 };
                HistoryRecordProbeResult t109LegacyProbe = t109ProbeSess.ProbeRecord(t109LegacyRec, false, true, CancellationToken.None);
                Assert(t109LegacyProbe.OnDiskPixelShiftCount == 4 && !string.IsNullOrEmpty(t109LegacyProbe.PixelShiftLaunchTarget),
                    "Legacy history records must detect existing NEF\\PixelShift folders on disk automatically");

                // After PixelShift folder is removed, FindProjectPixelShiftTarget must cleanly return false
                Directory.Delete(t109ExpectedPsRoot, true);
                int t109DeadCnt;
                string t109DeadTarget;
                Assert(!NxStudioBridge.FindProjectPixelShiftTarget(t109Dst, t109ExpectedPsRoot, t109LaunchTarget, 0, out t109DeadCnt, out t109DeadTarget),
                    "FindProjectPixelShiftTarget must return false when PixelShift files are gone from disk");

                Console.WriteLine("[110] Testing Nikon NEV/R3D/MP4 NCTG EXIF Parameter Decoding & Video MediaSpecSummary...");
                string t110Dir = Path.Combine(testRoot, "t110_nev_nctg");
                Directory.CreateDirectory(t110Dir);
                string t110NevPath = Path.Combine(t110Dir, "DSC_5424.NEV");
                File.WriteAllBytes(t110NevPath, BuildSyntheticNikonNctgVideo(
                    "NIKON CORPORATION", "NIKON ZR", 6048, 3402, 60000, 1001, 12,
                    10, 5000, 400, 100, 400, 500, 10, "NIKKOR Z 24-120mm f/4 S",
                    null, 0, true, "N-LOG"));

                MovInspectionResult t110Mov = MediaMetadataParser.InspectMovMetadata(t110NevPath, DateTime.Now);
                Assert(t110Mov.CameraModel == "NIKON ZR"
                    && t110Mov.LensModel == "NIKKOR Z 24-120mm f/4 S"
                    && t110Mov.FocalLengthText == "50mm"
                    && t110Mov.ApertureText == "f/4"
                    && t110Mov.ShutterSpeedText == "1/500s"
                    && t110Mov.IsoText == "ISO 400"
                    && t110Mov.ImageAreaLabel == "FX"
                    && t110Mov.ColorProfileLabel == "N-Log"
                    && t110Mov.VideoBitDepth == 12
                    && t110Mov.Width == 6048 && t110Mov.Height == 3402,
                    string.Format("NCTG EXIF decode mismatch: model={0} lens={1} fl={2} ap={3} sh={4} iso={5} area={6} prof={7} bits={8}",
                        t110Mov.CameraModel, t110Mov.LensModel, t110Mov.FocalLengthText, t110Mov.ApertureText,
                        t110Mov.ShutterSpeedText, t110Mov.IsoText, t110Mov.ImageAreaLabel, t110Mov.ColorProfileLabel, t110Mov.VideoBitDepth));

                ScanResult t110Sr = MediaScanner.Scan(t110Dir, new IngestRules(), CancellationToken.None);
                Assert(t110Sr.Items.Count == 1, "Expected 1 scanned NEV item");
                MediaItem t110Item = t110Sr.Items[0];
                Assert(t110Item.MediaSpecSummary == "NIKON ZR · 50mm · f/4 · 1/500s · ISO 400",
                    "Scanned NEV MediaSpecSummary mismatch: " + t110Item.MediaSpecSummary);
                Assert(t110Item.MediaSpecToolTip.Contains("NIKKOR Z 24-120mm f/4 S")
                    && t110Item.MediaSpecToolTip.Contains("1/500s")
                    && t110Item.MediaSpecToolTip.Contains("N-RAW"),
                    "Scanned NEV MediaSpecToolTip must contain lens, exposure, and codec: " + t110Item.MediaSpecToolTip);
                FileDetailMetadataSummary t110Detail = FileDetailMetadataSummary.Build(t110Item, t110NevPath, "NEV\\DSC_5424.NEV");
                Assert(t110Detail.ShowCameraLens && t110Detail.CameraLensText == "NIKON ZR · NIKKOR Z 24-120mm f/4 S"
                    && t110Detail.ShowExposureRating && t110Detail.ExposureRatingLabel == "拍摄参数"
                    && t110Detail.ExposureRatingText == "50mm · f/4 · 1/500s · ISO 400",
                    string.Format("NEV detail summary mismatch: gear={0} exp={1}", t110Detail.CameraLensText, t110Detail.ExposureRatingText));

                // Fallback test: empty LensModel -> LensSpecification 0x0110A432 + legacy ISO tag 0x01108827
                string t110FbPath = Path.Combine(t110Dir, "DSC_5425.NEV");
                File.WriteAllBytes(t110FbPath, BuildSyntheticNikonNctgVideo(
                    "NIKON CORPORATION", "NIKON Z 8", 8256, 4644, 24000, 1001, 12,
                    10, 480, 280, 100, 0, 350, 10, "",
                    new uint[] { 240, 10, 700, 10, 280, 100, 280, 100 }, 1600, false, "RWGLOG3G10"));
                MovInspectionResult t110Fb = MediaMetadataParser.InspectMovMetadata(t110FbPath, DateTime.Now);
                Assert(t110Fb.LensModel == "24-70mm f/2.8"
                    && t110Fb.IsoText == "ISO 1600"
                    && t110Fb.ShutterSpeedText == "1/48s"
                    && t110Fb.ApertureText == "f/2.8"
                    && t110Fb.ColorProfileLabel == "Log3G10",
                    string.Format("NCTG fallback decode mismatch: lens={0} iso={1} sh={2} ap={3} prof={4}",
                        t110Fb.LensModel, t110Fb.IsoText, t110Fb.ShutterSpeedText, t110Fb.ApertureText, t110Fb.ColorProfileLabel));

                // Video with CameraModel ONLY (no exposure EXIF) must show video spec + duration instead of just CameraModel
                MediaItem t110NoExifVid = new MediaItem
                {
                    FileName = "A001_C001.R3D",
                    Category = MediaCategories.R3D,
                    Subcategory = "RAW",
                    CameraModel = "RED KOMODO",
                    VideoWidth = 6144,
                    VideoHeight = 3160,
                    VideoFps = 59.94,
                    DurationSeconds = 12.0,
                    VideoCodec = "REDCODE RAW (6144×3160 · 59.94 fps)"
                };
                Assert(t110NoExifVid.MediaSpecSummary == "RED KOMODO · 0:12 · REDCODE RAW (6144×3160 · 59.94 fps)",
                    "Video without exposure EXIF must include video codec and duration, got: " + t110NoExifVid.MediaSpecSummary);

                Console.WriteLine("[111] Testing Built-in Log->Rec.709 3D LUTs, .cube 3D/1D Parser, Auto Profile Matching, Inline Video Resolver & LUT Settings Persistence...");
                // 111a. Built-in N-Log, RED Log3G10, HLG, S-Log3, C-Log3 monotonic & middle-gray sanity
                double oR, oG, oB;
                Lut3DService.TransformNikonNLogToRec709(372.0 / 1023.0, 372.0 / 1023.0, 372.0 / 1023.0, out oR, out oG, out oB);
                Assert(oR > 0.40 && oR < 0.52 && Math.Abs(oR - oG) < 0.005 && Math.Abs(oR - oB) < 0.005,
                    string.Format("Nikon N-Log 18% middle gray (372/1023) must map neutrally to ~0.46 sRGB, got ({0:0.###},{1:0.###},{2:0.###})", oR, oG, oB));

                Lut3DService.TransformRedLog3G10ToRec709(0.3333, 0.3333, 0.3333, out oR, out oG, out oB);
                Assert(oR > 0.40 && oR < 0.52 && Math.Abs(oR - oG) < 0.005 && Math.Abs(oR - oB) < 0.005,
                    string.Format("RED Log3G10 18% middle gray (0.3333) must map neutrally to ~0.46 sRGB, got ({0:0.###},{1:0.###},{2:0.###})", oR, oG, oB));

                string[] t111Presets = new string[]
                {
                    LutPresetIds.NikonNLog, LutPresetIds.RedLog3G10, LutPresetIds.HlgBt2100,
                    LutPresetIds.SonySLog3, LutPresetIds.CanonCLog3
                };
                for (int pi = 0; pi < t111Presets.Length; pi++)
                {
                    string lutErr;
                    Lut3DData presetLut = Lut3DService.GetLut(t111Presets[pi], out lutErr);
                    Assert(presetLut != null && string.IsNullOrEmpty(lutErr) && presetLut.Size == 33 && presetLut.RgbTable.Length == 33 * 33 * 33 * 3,
                        "Built-in LUT preset failed to build: " + t111Presets[pi]);
                    double dR, dG, dB, hR, hG, hB;
                    presetLut.Evaluate(0.15, 0.15, 0.15, out dR, out dG, out dB);
                    presetLut.Evaluate(0.85, 0.85, 0.85, out hR, out hG, out hB);
                    Assert(hR > dR + 0.35 && hG > dG + 0.35 && hB > dB + 0.35,
                        "Built-in LUT preset must increase luminance monotonically: " + t111Presets[pi]);
                    System.Windows.Media.Imaging.WriteableBitmap atlasBmp = Lut3DEffect.BuildAtlasBitmap(presetLut);
                    Assert(atlasBmp != null && atlasBmp.PixelWidth == 280 && atlasBmp.PixelHeight == 175,
                        "LUT atlas bitmap dimensions must be exact 280x175 (8x5 guttered 35x35 tiles)");
                }

                // 111b. Standard 3D .cube parser (2x2x2 channel-swap + DOMAIN_MIN/MAX) & 1D .cube parser
                string t111Cube3D =
                    "# Sample 2x2x2 R<->B swap LUT\n" +
                    "TITLE \"SwapRB\"\n" +
                    "DOMAIN_MIN 0.0 0.0 0.0\n" +
                    "DOMAIN_MAX 1.0 1.0 1.0\n" +
                    "LUT_3D_SIZE 2\n" +
                    "0 0 0\n" +
                    "0 0 1\n" +
                    "0 1 0\n" +
                    "0 1 1\n" +
                    "1 0 0\n" +
                    "1 0 1\n" +
                    "1 1 0\n" +
                    "1 1 1\n";
                string t111ParseErr;
                Lut3DData t111Parsed3D = Lut3DService.ParseCubeText(t111Cube3D, "file:test.cube", "test", out t111ParseErr);
                Assert(t111Parsed3D != null && string.IsNullOrEmpty(t111ParseErr) && t111Parsed3D.Title == "SwapRB",
                    "3D .cube parsing failed: " + t111ParseErr);
                t111Parsed3D.Evaluate(0.8, 0.3, 0.1, out oR, out oG, out oB);
                Assert(Math.Abs(oR - 0.1) < 0.02 && Math.Abs(oG - 0.3) < 0.02 && Math.Abs(oB - 0.8) < 0.02,
                    string.Format("3D .cube R<->B swap evaluation mismatch: got ({0:0.###},{1:0.###},{2:0.###})", oR, oG, oB));

                string t111Cube1D = "TITLE \"Invert1D\"\nLUT_1D_SIZE 2\n1 1 1\n0 0 0\n";
                Lut3DData t111Parsed1D = Lut3DService.ParseCubeText(t111Cube1D, "file:inv.cube", "inv", out t111ParseErr);
                Assert(t111Parsed1D != null && string.IsNullOrEmpty(t111ParseErr), "1D .cube parsing failed: " + t111ParseErr);
                t111Parsed1D.Evaluate(0.25, 0.5, 0.75, out oR, out oG, out oB);
                Assert(Math.Abs(oR - 0.75) < 0.02 && Math.Abs(oG - 0.5) < 0.02 && Math.Abs(oB - 0.25) < 0.02,
                    string.Format("1D .cube invert evaluation mismatch: got ({0:0.###},{1:0.###},{2:0.###})", oR, oG, oB));

                // 111c. Auto LUT resolution (Log/HLG videos match; normal Rec.709 video & NEF photos stay Off)
                MediaItem t111NlogVid = new MediaItem { Category = MediaCategories.NEV, Subcategory = "Proxy", ColorProfileLabel = "N-Log" };
                MediaItem t111Log3gVid = new MediaItem { Category = MediaCategories.R3D, Subcategory = "RAW", ColorProfileLabel = "Log3G10" };
                MediaItem t111HlgVid = new MediaItem { Category = MediaCategories.H265, Subcategory = "Video", ColorProfileLabel = "HLG" };
                MediaItem t111Rec709Vid = new MediaItem { Category = MediaCategories.H264, Subcategory = "Video", ColorProfileLabel = "STANDARD" };
                MediaItem t111Photo = new MediaItem { Category = MediaCategories.NEF, Subcategory = "Standard", ColorProfileLabel = "N-Log" };
                Assert(Lut3DService.ResolveEffectiveLutId(LutPresetIds.Auto, t111NlogVid) == LutPresetIds.NikonNLog
                    && Lut3DService.ResolveEffectiveLutId(LutPresetIds.Auto, t111Log3gVid) == LutPresetIds.RedLog3G10
                    && Lut3DService.ResolveEffectiveLutId(LutPresetIds.Auto, t111HlgVid) == LutPresetIds.HlgBt2100
                    && Lut3DService.ResolveEffectiveLutId(LutPresetIds.Auto, t111Rec709Vid) == LutPresetIds.Off
                    && Lut3DService.ResolveEffectiveLutId(LutPresetIds.Auto, t111Photo) == LutPresetIds.Off,
                    "Auto LUT resolver must match Log/HLG videos only and never double-grade Rec.709 videos or photos");

                // 111d. Inline playable video path resolver (direct MP4/MOV + paired proxy fallback for NEV/R3D + none for solo NEV/NEF)
                string t111VidDir = Path.Combine(testRoot, "t111_vid_resolve");
                Directory.CreateDirectory(t111VidDir);
                string t111Mp4 = Path.Combine(t111VidDir, "CLIP_01.MP4");
                string t111Nev = Path.Combine(t111VidDir, "CLIP_01.NEV");
                string t111SoloNev = Path.Combine(t111VidDir, "SOLO_02.NEV");
                File.WriteAllBytes(t111Mp4, new byte[16]);
                File.WriteAllBytes(t111Nev, new byte[16]);
                File.WriteAllBytes(t111SoloNev, new byte[16]);
                bool t111UsingProxy;
                string t111P1 = FileDetailMetadataSummary.ResolveInlinePlayableVideoPath(
                    new MediaItem { SourcePath = t111Mp4, Category = MediaCategories.H264 }, t111Mp4, out t111UsingProxy);
                Assert(t111P1 == t111Mp4 && !t111UsingProxy, "Direct MP4 must resolve directly with UsingProxy=false");
                string t111P2 = FileDetailMetadataSummary.ResolveInlinePlayableVideoPath(
                    new MediaItem { SourcePath = t111Nev, Category = MediaCategories.NEV, PairedProxyPath = t111Mp4 }, t111Nev, out t111UsingProxy);
                Assert(t111P2 == t111Mp4 && t111UsingProxy, "NEV with existing paired MP4 proxy must resolve to paired proxy with UsingProxy=true");
                string t111P3 = FileDetailMetadataSummary.ResolveInlinePlayableVideoPath(
                    new MediaItem { SourcePath = t111SoloNev, Category = MediaCategories.NEV }, t111SoloNev, out t111UsingProxy);
                Assert(string.IsNullOrEmpty(t111P3) && !t111UsingProxy, "Solo NEV without paired proxy must return empty inline path");

                // 111e. LUT settings persistence & legacy JSON upgrade
                string t111SettingsFile = Path.Combine(testRoot, "t111_lut_settings.json");
                File.WriteAllText(t111SettingsFile, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings t111Legacy = PuddingIngest.Core.SettingsStore.LoadFromFile(t111SettingsFile);
                Assert(t111Legacy.VideoLutSelection == LutPresetIds.Auto
                    && Math.Abs(t111Legacy.VideoLutStrength - 1.0) < 0.001
                    && t111Legacy.CustomLutPaths != null && t111Legacy.CustomLutPaths.Count == 0,
                    "Legacy settings missing LUT fields must default cleanly to Auto / 1.0 / empty list");
                t111Legacy.VideoLutSelection = LutPresetIds.FilePrefix + @"D:\LUTs\Nikon_NLog.cube";
                t111Legacy.VideoLutStrength = 0.75;
                t111Legacy.CustomLutPaths = IngestSettings.RecordCustomLutPath(t111Legacy.CustomLutPaths, @"D:\LUTs\Nikon_NLog.cube", IngestSettings.MaxCustomLutPaths);
                PuddingIngest.Core.SettingsStore.SaveToFile(t111Legacy, t111SettingsFile);
                IngestSettings t111Reloaded = PuddingIngest.Core.SettingsStore.LoadFromFile(t111SettingsFile);
                Assert(t111Reloaded.VideoLutSelection == LutPresetIds.FilePrefix + @"D:\LUTs\Nikon_NLog.cube"
                    && Math.Abs(t111Reloaded.VideoLutStrength - 0.75) < 0.001
                    && t111Reloaded.CustomLutPaths.Count == 1,
                    "Custom LUT settings must roundtrip cleanly through JSON save/load");

                // ---------------------------------------------------------
                // 112. NAS Safe Mode Batch Pipeline, Mapped Drive Detection, Preallocation Skip & Timestamps
                // ---------------------------------------------------------
                Console.WriteLine("[112] Testing NAS Safe Mode Batch Pipeline (>16 Files, In-Handle SetFileTime, Mapped Drive & Cancel Cleanup)...");
                Assert(DriveService.ClassifyQuickRootMediaKind(@"\\192.168.1.20\Photos\", null, null) == StorageMediaKind.Network
                    && DriveService.ClassifyQuickRootMediaKind(@"Z:\", DriveType.Network, null) == StorageMediaKind.Network
                    && DriveService.ClassifyQuickRootMediaKind(@"C:\", DriveType.Fixed, @"\\192.168.1.20\Photos\") == StorageMediaKind.Network
                    && DriveService.ClassifyQuickRootMediaKind(@"D:\", DriveType.Fixed, @"\\?\Volume{00000000-0000-0000-0000-000000000001}\") == StorageMediaKind.Unknown,
                    "ClassifyQuickRootMediaKind must accurately classify UNC, Windows mapped network drives, and UNC junctions");

                Assert(!SafeCopier.ShouldPreallocateTargetFile(StorageMediaKind.Network, 2L * 1024L * 1024L * 1024L)
                    && SafeCopier.ShouldPreallocateTargetFile(StorageMediaKind.Ssd, 2L * 1024L * 1024L)
                    && !SafeCopier.ShouldPreallocateTargetFile(StorageMediaKind.Ssd, 512 * 1024),
                    "ShouldPreallocateTargetFile must skip preallocation on NAS/Network targets and preserve >=1MB local preallocation");

                Assert(SafeCopier.DecideUseNasSafeBatching("strict", StorageMediaKind.Network, false, StorageMediaKind.Unknown, 4)
                    && SafeCopier.DecideUseNasSafeBatching("strict", StorageMediaKind.Ssd, true, StorageMediaKind.Network, 4)
                    && !SafeCopier.DecideUseNasSafeBatching("buffered", StorageMediaKind.Network, false, StorageMediaKind.Unknown, 4)
                    && !SafeCopier.DecideUseNasSafeBatching("strict", StorageMediaKind.Ssd, false, StorageMediaKind.Unknown, 4)
                    && !SafeCopier.DecideUseNasSafeBatching("strict", StorageMediaKind.Hdd, false, StorageMediaKind.Unknown, 4),
                    "DecideUseNasSafeBatching must activate strictly for Safe Mode when primary or secondary target is Network");

                string t112Src = Path.Combine(testRoot, "t112_nas_src");
                string t112SrcDup = Path.Combine(testRoot, "t112_nas_src_dup");
                string t112Dst = Path.Combine(testRoot, "t112_nas_dst");
                Directory.CreateDirectory(t112Src);
                Directory.CreateDirectory(t112SrcDup);
                List<MediaItem> t112Items = new List<MediaItem>();
                string t112LockedPath = null;
                string t112WavPath = Path.Combine(t112Src, "NASB_00.WAV");
                File.WriteAllBytes(t112WavPath, Encoding.ASCII.GetBytes("T112_NAS_SAFE_PAIRED_WAV"));
                DateTime t112RefCreatedUtc = new DateTime(2025, 6, 15, 8, 30, 0, DateTimeKind.Utc);
                DateTime t112RefModifiedUtc = new DateTime(2025, 6, 15, 9, 45, 20, DateTimeKind.Utc);
                Dictionary<string, string> t112ExpectedShas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                for (int idx = 0; idx < 19; idx++)
                {
                    string fn = string.Format("NASB_{0:D2}.NEF", idx);
                    string sp = Path.Combine(t112Src, fn);
                    byte[] payload = Encoding.ASCII.GetBytes("NAS_SAFE_BATCH_PAYLOAD_" + idx + "_" + new string('X', 2048));
                    File.WriteAllBytes(sp, payload);
                    if (idx == 0)
                    {
                        File.SetCreationTimeUtc(sp, t112RefCreatedUtc);
                        File.SetLastWriteTimeUtc(sp, t112RefModifiedUtc);
                    }
                    if (idx == 7)
                    {
                        File.SetAttributes(sp, FileAttributes.ReadOnly);
                        t112LockedPath = sp;
                    }
                    t112ExpectedShas[fn] = SafeCopier.ComputeSha256(sp, CancellationToken.None);
                    t112Items.Add(new MediaItem
                    {
                        SourcePath = sp,
                        FileName = fn,
                        Category = MediaCategories.NEF,
                        Subcategory = "Standard",
                        SizeBytes = payload.Length,
                        PairedVoicePath = (idx == 0) ? t112WavPath : null,
                        PairedVoiceSizeBytes = (idx == 0) ? new FileInfo(t112WavPath).Length : 0,
                        IsSelected = true
                    });
                }
                // 20th file collides with NASB_02.NEF inside the first 16-file batch
                string t112DupPath = Path.Combine(t112SrcDup, "NASB_02.NEF");
                File.WriteAllBytes(t112DupPath, Encoding.ASCII.GetBytes("NAS_SAFE_BATCH_COLLISION_NASB_02"));
                string t112DupSha = SafeCopier.ComputeSha256(t112DupPath, CancellationToken.None);
                t112Items.Insert(3, new MediaItem
                {
                    SourcePath = t112DupPath,
                    FileName = "NASB_02.NEF",
                    Category = MediaCategories.NEF,
                    Subcategory = "Standard",
                    SizeBytes = new FileInfo(t112DupPath).Length,
                    IsSelected = true
                });

                SafeCopier t112Copier = new SafeCopier();
                t112Copier.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Network; };
                CopyExecutionResult t112Res = t112Copier.Execute(
                    t112Items, t112Dst, null, "cut", "strict", true, new IngestRules { KeepProtectedOnCut = true }, CancellationToken.None, null, null);
                try { if (t112LockedPath != null && File.Exists(t112LockedPath)) File.SetAttributes(t112LockedPath, FileAttributes.Normal); } catch { }
                Assert(t112Res.Succeeded && t112Res.UsedNasSafeBatching && t112Res.SkippedTargetPreallocation
                    && !t112Res.UsedPrimaryWriteThrough && !t112Res.UsedDecoupledPipeline && !t112Res.UsedFastNoReadback
                    && t112Res.SuccessCount == 20 && t112Res.ProtectedKeptCount == 1 && t112Res.ErrorCount == 0,
                    string.Format("NAS safe batch cut (>16 files) must succeed with batching & no prealloc (succ={0}, kept={1}, err={2}, batch={3})",
                        t112Res.SuccessCount, t112Res.ProtectedKeptCount, t112Res.ErrorCount, t112Res.UsedNasSafeBatching));
                Assert(File.Exists(t112Res.ReportPath) && File.Exists(t112Res.CsvReportPath) && File.Exists(t112Res.MhlReportPath)
                    && Directory.GetFiles(t112Dst, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0
                    && File.Exists(Path.Combine(t112Dst, "NEF", "NASB_02_1.NEF"))
                    && File.Exists(Path.Combine(t112Dst, "NEF", "NASB_00.WAV")),
                    "NAS safe batch must emit TXT/CSV/MHL, prevent in-batch collisions, commit paired WAV, and leave zero .puddingpart");
                Assert(File.Exists(t112LockedPath) && !File.Exists(t112WavPath) && !File.Exists(t112DupPath)
                    && !File.Exists(Path.Combine(t112Src, "NASB_00.NEF")) && !File.Exists(Path.Combine(t112Src, "NASB_18.NEF")),
                    "NAS safe batch cut must keep ReadOnly source and remove all unlocked verified sources + paired WAV");
                string t112Committed00 = Path.Combine(t112Dst, "NEF", "NASB_00.NEF");
                Assert(string.Equals(SafeCopier.ComputeSha256(t112Committed00, CancellationToken.None), t112ExpectedShas["NASB_00.NEF"], StringComparison.OrdinalIgnoreCase)
                    && string.Equals(SafeCopier.ComputeSha256(Path.Combine(t112Dst, "NEF", "NASB_02_1.NEF"), CancellationToken.None), t112DupSha, StringComparison.OrdinalIgnoreCase),
                    "NAS safe batch committed files must match source SHA-256 bit-for-bit");
                FileInfo t112Fi00 = new FileInfo(t112Committed00);
                Assert(Math.Abs((t112Fi00.CreationTimeUtc - t112RefCreatedUtc).TotalSeconds) < 2.0
                    && Math.Abs((t112Fi00.LastWriteTimeUtc - t112RefModifiedUtc).TotalSeconds) < 2.0,
                    string.Format("In-handle SetFileTime must preserve source timestamps (got created={0:o}, modified={1:o})",
                        t112Fi00.CreationTimeUtc, t112Fi00.LastWriteTimeUtc));

                // Mid-batch cancellation in NAS safe mode must dispose handles cleanly and leave zero .puddingpart files
                string t112CancelSrc = Path.Combine(testRoot, "t112_cancel_src");
                string t112CancelDst = Path.Combine(testRoot, "t112_cancel_dst");
                Directory.CreateDirectory(t112CancelSrc);
                List<MediaItem> t112CancelItems = new List<MediaItem>();
                for (int idx = 0; idx < 6; idx++)
                {
                    string sp = Path.Combine(t112CancelSrc, "NC_" + idx + ".NEF");
                    File.WriteAllBytes(sp, new byte[64 * 1024]);
                    t112CancelItems.Add(new MediaItem { SourcePath = sp, FileName = "NC_" + idx + ".NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = 64 * 1024, IsSelected = true });
                }
                using (CancellationTokenSource t112Cts = new CancellationTokenSource())
                {
                    int seen = 0;
                    CopyExecutionResult t112CancelRes = t112Copier.Execute(
                        t112CancelItems, t112CancelDst, null, "copy", "strict", false, new IngestRules(), t112Cts.Token,
                        delegate(CopyProgressSnapshot snap)
                        {
                            if (snap != null && snap.CurrentIndex >= 3 && Interlocked.Increment(ref seen) == 1)
                                t112Cts.Cancel();
                        }, null);
                    Assert(t112CancelRes.WasAborted
                        && Directory.GetFiles(t112CancelDst, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                        "Cancelling mid-batch in NAS safe mode must dispose open handles and delete all uncommitted .puddingpart files");
                }

                // ---------------------------------------------------------
                // 113. Depth-2 Overlapped Zero-Copy NO_BUFFERING SHA-256 & Calm Fast Mode Status Badges
                // ---------------------------------------------------------
                Console.WriteLine("[113] Testing Depth-2 Overlapped Zero-Copy SHA-256 (0B / 128KB / 6MB / 13MB) & Calm Fast Mode Badges...");
                string t113Dir = Path.Combine(testRoot, "t113_depth2_sha");
                Directory.CreateDirectory(t113Dir);
                int[] t113Sizes = new int[] { 0, 128 * 1024 + 17, 6 * 1024 * 1024 + 77, 13 * 1024 * 1024 + 333 };
                using (AlignedNativeBufferPool t113Pool = new AlignedNativeBufferPool(AlignedNativeBufferPool.DefaultBufferSize, 6))
                {
                    for (int si = 0; si < t113Sizes.Length; si++)
                    {
                        string fPath = Path.Combine(t113Dir, "D2_" + si + ".bin");
                        byte[] data = new byte[t113Sizes[si]];
                        for (int k = 0; k < data.Length; k += 251)
                            data[k] = (byte)(((k * 31) + si * 7) & 0xFF);
                        File.WriteAllBytes(fPath, data);

                        string refHex;
                        using (System.Security.Cryptography.SHA256 refSha = System.Security.Cryptography.SHA256.Create())
                        {
                            refHex = BitConverter.ToString(refSha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                        }

                        long maxReported = -1;
                        string fastHex;
                        bool usedZeroCopy = FastSha256Engine.TryComputeSha256NoBufferingZeroCopy(
                            fPath, CancellationToken.None,
                            delegate(long doneB) { if (doneB > maxReported) maxReported = doneB; },
                            t113Pool, out fastHex);
                        Assert(usedZeroCopy && string.Equals(fastHex, refHex, StringComparison.OrdinalIgnoreCase) && maxReported == data.Length,
                            string.Format("Depth-2 zero-copy SHA-256 mismatch for size={0} (used={1}, maxRep={2})", data.Length, usedZeroCopy, maxReported));
                    }
                    Assert(t113Pool.TotalAllocated <= 3 && t113Pool.ReuseCount > 0,
                        string.Format("Depth-2 pool must reuse <=3 native buffers cleanly (alloc={0}, reuse={1})", t113Pool.TotalAllocated, t113Pool.ReuseCount));
                }

                // Verify Fast Mode badges stay calm/neutral (no repetitive "(未回读)") while keeping honest manifest codes
                string t113FastSrc = Path.Combine(t113Dir, "fast_src");
                string t113FastDst = Path.Combine(t113Dir, "fast_dst");
                Directory.CreateDirectory(t113FastSrc);
                string t113Sample = Path.Combine(t113FastSrc, "CALM_01.NEF");
                File.WriteAllBytes(t113Sample, Encoding.ASCII.GetBytes("CALM_FAST_MODE_DATA"));
                MediaItem t113Item = new MediaItem { SourcePath = t113Sample, FileName = "CALM_01.NEF", Category = MediaCategories.NEF, Subcategory = "Standard", SizeBytes = 19, IsSelected = true };
                CopyExecutionResult t113FastRes = copier.Execute(
                    new List<MediaItem> { t113Item }, t113FastDst, null, "copy", "buffered", false, new IngestRules(), CancellationToken.None, null, null);
                Assert(t113FastRes.Succeeded && t113Item.StatusBadge == "已高速复制"
                    && t113FastRes.Entries.Count == 1 && t113FastRes.Entries[0].Status == "COPIED_FAST_NO_READBACK",
                    "Fast mode UI badge must be calm ('已高速复制') while manifest status remains honest ('COPIED_FAST_NO_READBACK'), got: " + t113Item.StatusBadge);

                // ---------------------------------------------------------
                // 114. Follow-System Theme Mode (Registry Parser, Default, Legacy Migration) & History Average Speed
                // ---------------------------------------------------------
                Console.WriteLine("[114] Testing Follow-System Theme Mode (Registry Parser, Default, Legacy Migration) & History Average Speed...");
                Assert(Win11Backdrop.ParseAppsUseLightThemeValue(0)
                    && !Win11Backdrop.ParseAppsUseLightThemeValue(1)
                    && Win11Backdrop.ParseAppsUseLightThemeValue(null)
                    && Win11Backdrop.ParseAppsUseLightThemeValue("bad_value"),
                    "ParseAppsUseLightThemeValue must map 0->Dark, 1->Light, null/invalid->Dark fallback");

                Assert(IngestSettings.NormalizeThemeMode(null) == "system"
                    && IngestSettings.NormalizeThemeMode("") == "system"
                    && IngestSettings.NormalizeThemeMode("unknown") == "system"
                    && IngestSettings.NormalizeThemeMode("SYSTEM") == "system"
                    && IngestSettings.NormalizeThemeMode("DARK") == "dark"
                    && IngestSettings.NormalizeThemeMode("Light") == "light",
                    "NormalizeThemeMode must canonicalize theme mode strings and default to 'system'");

                Assert(IngestSettings.ResolveEffectiveDarkTheme("system", true)
                    && !IngestSettings.ResolveEffectiveDarkTheme("system", false)
                    && IngestSettings.ResolveEffectiveDarkTheme("dark", false)
                    && !IngestSettings.ResolveEffectiveDarkTheme("light", true),
                    "ResolveEffectiveDarkTheme must honor explicit dark/light and follow systemIsDark for 'system'");

                IngestSettings t114Def = IngestSettings.CreateDefault();
                Assert(t114Def.ThemeMode == "system" && t114Def.DarkTheme == Win11Backdrop.IsSystemDarkTheme(),
                    "Default settings must start in Follow-System ('system') theme mode synced with OS theme");

                string t114SysPath = Path.Combine(testRoot, "t114_system_theme.json");
                SettingsStore.SaveToFile(t114Def, t114SysPath);
                IngestSettings t114SysLoaded = SettingsStore.LoadFromFile(t114SysPath);
                Assert(t114SysLoaded.ThemeMode == "system" && t114SysLoaded.DarkTheme == Win11Backdrop.IsSystemDarkTheme(),
                    "Follow-System theme mode must roundtrip JSON cleanly and resolve live OS dark/light state");

                string t114LegacyLightPath = Path.Combine(testRoot, "t114_legacy_light.json");
                File.WriteAllText(t114LegacyLightPath, "{\"SettingsVersion\":3,\"DarkTheme\":false}");
                IngestSettings t114LegacyLight = SettingsStore.LoadFromFile(t114LegacyLightPath);
                Assert(t114LegacyLight.ThemeMode == "light" && !t114LegacyLight.DarkTheme,
                    "Legacy JSON with DarkTheme=false (no ThemeMode) must migrate to explicit 'light' mode");

                string t114LegacyDarkPath = Path.Combine(testRoot, "t114_legacy_dark.json");
                File.WriteAllText(t114LegacyDarkPath, "{\"SettingsVersion\":3,\"DarkTheme\":true}");
                IngestSettings t114LegacyDark = SettingsStore.LoadFromFile(t114LegacyDarkPath);
                Assert(t114LegacyDark.ThemeMode == "dark" && t114LegacyDark.DarkTheme,
                    "Legacy JSON with DarkTheme=true (no ThemeMode) must migrate to explicit 'dark' mode");

                Assert(FormatUtilities.FormatHistoryAverageSpeed(0, 10.0) == ""
                    && FormatUtilities.FormatHistoryAverageSpeed(1024L * 1024L, 0.02) == ""
                    && FormatUtilities.FormatHistoryAverageSpeed(1024L * 1024L, double.NaN) == "",
                    "FormatHistoryAverageSpeed must return empty string for zero bytes or invalid/near-zero durations");
                string t114SpdGb = FormatUtilities.FormatHistoryAverageSpeed((long)(2.5 * 1024 * 1024 * 1024), 1.0);
                string t114SpdMb = FormatUtilities.FormatHistoryAverageSpeed(10L * 1024L * 1024L, 0.1);
                string t114SpdKb = FormatUtilities.FormatHistoryAverageSpeed(512L * 1024L, 1.0);
                Assert(t114SpdGb == "均速 2.50 GB/s" && t114SpdMb == "均速 100.0 MB/s" && t114SpdKb == "均速 512 KB/s",
                    string.Format("FormatHistoryAverageSpeed formatting mismatch: GB='{0}', MB='{1}', KB='{2}'", t114SpdGb, t114SpdMb, t114SpdKb));

                // ---------------------------------------------------------
                // 115. Coalesced Async Settings Persistence, Sync Supersede Guard, ThumbnailDisplaySettings & Lazy Badge ToolTips
                // ---------------------------------------------------------
                Console.WriteLine("[115] Testing Coalesced Async Settings Save, Sync Supersede Guard & Slim Card Helpers...");
                string t115Path = Path.Combine(testRoot, "t115_coalesced_settings.json");
                IngestSettings t115Set = IngestSettings.CreateDefault();
                t115Set.InspectorViewMode = "grid";
                SettingsStore.SaveToFileAsyncCoalesced(t115Set, t115Path, 160);
                t115Set.InspectorViewMode = "small";
                SettingsStore.SaveToFileAsyncCoalesced(t115Set, t115Path, 160);
                t115Set.InspectorViewMode = "list";
                SettingsStore.SaveToFileAsyncCoalesced(t115Set, t115Path, 160);
                SettingsStore.FlushPendingSavesForFile(t115Path);
                IngestSettings t115Loaded = SettingsStore.LoadFromFile(t115Path);
                Assert(t115Loaded != null && t115Loaded.InspectorViewMode == "list",
                    "FlushPendingSavesForFile must immediately persist the latest coalesced async settings snapshot ('list')");

                // Sync SaveToFile must supersede an older delayed async write so stale snapshots never clobber newer state
                string t115RacePath = Path.Combine(testRoot, "t115_race_settings.json");
                t115Set.InspectorViewMode = "small";
                SettingsStore.SaveToFileAsyncCoalesced(t115Set, t115RacePath, 120);
                t115Set.InspectorViewMode = "grid";
                SettingsStore.SaveToFile(t115Set, t115RacePath);
                Thread.Sleep(220);
                IngestSettings t115AfterWait = SettingsStore.LoadFromFile(t115RacePath);
                Assert(t115AfterWait != null && t115AfterWait.InspectorViewMode == "grid",
                    "Older queued async settings write must NOT overwrite a newer synchronous SaveToFile");

                // ThumbnailDisplaySettings INotifyPropertyChanged fires strictly on change
                ThumbnailDisplaySettings t115Disp = new ThumbnailDisplaySettings();
                int t115PropEvents = 0;
                t115Disp.PropertyChanged += delegate(object s, System.ComponentModel.PropertyChangedEventArgs ev)
                {
                    if (ev != null && ev.PropertyName == "ImageStretch") t115PropEvents++;
                };
                t115Disp.ImageStretch = System.Windows.Media.Stretch.Uniform; // same as initial -> 0
                t115Disp.ImageStretch = System.Windows.Media.Stretch.UniformToFill; // change -> 1
                t115Disp.ImageStretch = System.Windows.Media.Stretch.UniformToFill; // same -> 1
                t115Disp.ImageStretch = System.Windows.Media.Stretch.Uniform; // change -> 2
                Assert(t115PropEvents == 2 && t115Disp.ImageStretch == System.Windows.Media.Stretch.Uniform,
                    "ThumbnailDisplaySettings must raise PropertyChanged strictly on actual ImageStretch changes");

                MediaItem t115Px = new MediaItem { Category = MediaCategories.NEF, Subcategory = "PixelShift" };
                MediaItem t115Fc = new MediaItem { Category = MediaCategories.NEF, Subcategory = "FocusShift" };
                MediaItem t115Pr = new MediaItem { Category = MediaCategories.NEV, Subcategory = "Proxy", FileName = "A.MP4" };
                MediaItem t115Std = new MediaItem { Category = MediaCategories.JPG, Subcategory = "Standalone" };
                Assert(t115Px.HasSpecialTag && t115Px.SpecialBadgeToolTip.Contains("像素变化")
                    && t115Fc.HasSpecialTag && t115Fc.SpecialBadgeToolTip.Contains("焦距变化")
                    && t115Pr.HasSpecialTag && t115Pr.SpecialBadgeToolTip.Contains("代理")
                    && !t115Std.HasSpecialTag && t115Std.SpecialBadgeToolTip == "",
                    "MediaItem.SpecialBadgeToolTip must resolve accurately for lazy special-media vector badges");

                // ---------------------------------------------------------
                // 116. VirtualizingTilePanel Persistent Container Pool Across Category Switches & Reference Release
                // ---------------------------------------------------------
                Console.WriteLine("[116] Testing VirtualizingTilePanel Persistent Container Reuse Across Source Switches & EmptyPoolSentinel Release...");
                Exception t116StaErr = null;
                Thread t116Sta = new Thread(delegate()
                {
                    try
                    {
                        System.Windows.DataTemplate tpl = new System.Windows.DataTemplate();
                        tpl.VisualTree = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.Border));

                        VirtualizingTilePanel panel = new VirtualizingTilePanel();
                        panel.CompactMode = true;
                        panel.ItemTemplate = tpl;

                        List<MediaItem> listA = new List<MediaItem>();
                        for (int i = 0; i < 80; i++)
                            listA.Add(new MediaItem { SourcePath = "A_" + i + ".NEF", FileName = "A_" + i + ".NEF", Category = MediaCategories.NEF, Subcategory = "Standard" });
                        List<MediaItem> listB = new List<MediaItem>();
                        for (int i = 0; i < 40; i++)
                            listB.Add(new MediaItem { SourcePath = "B_" + i + ".JPG", FileName = "B_" + i + ".JPG", Category = MediaCategories.JPG, Subcategory = "Standalone" });
                        List<MediaItem> listC = new List<MediaItem>();
                        for (int i = 0; i < 6; i++)
                            listC.Add(new MediaItem { SourcePath = "C_" + i + ".HIF", FileName = "C_" + i + ".HIF", Category = MediaCategories.HIF, Subcategory = "Standalone" });

                        System.Windows.Size viewport = new System.Windows.Size(1100, 620);
                        System.Windows.Rect arrangeRect = new System.Windows.Rect(0, 0, 1100, 620);

                        // 1. Bind List A (80 items) -> creates initial viewport + buffer container pool
                        panel.SetItemsSource(listA, true);
                        panel.Measure(viewport);
                        panel.Arrange(arrangeRect);
                        int initialCreated = panel.TotalCreatedContainerCount;
                        int initialPooled = panel.PooledContainerCount;
                        Assert(initialCreated > 0 && initialCreated == initialPooled && initialCreated < listA.Count,
                            string.Format("VirtualizingTilePanel should virtualize and create only viewport+buffer containers (created={0}, total={1})", initialCreated, listA.Count));
                        System.Windows.FrameworkElement c0A = panel.GetRealizedContainerAt(0);
                        Assert(c0A != null && object.ReferenceEquals(c0A.DataContext, listA[0]),
                            "GetRealizedContainerAt(0) must return realized container bound to listA[0]");

                        // 2. Rapidly switch A -> B -> C -> A -> B -> A: ZERO new containers must be created!
                        panel.SetItemsSource(listB, true);
                        panel.Measure(viewport);
                        panel.Arrange(arrangeRect);
                        Assert(panel.TotalCreatedContainerCount == initialCreated,
                            string.Format("Switching to List B must reuse persistent pool with 0 allocations (before={0}, after={1})", initialCreated, panel.TotalCreatedContainerCount));
                        System.Windows.FrameworkElement c0B = panel.GetRealizedContainerAt(0);
                        Assert(c0B != null && object.ReferenceEquals(c0B.DataContext, listB[0]),
                            "Container 0 must rebind cleanly in-place to listB[0]");

                        panel.SetItemsSource(listC, true);
                        panel.Measure(viewport);
                        panel.Arrange(arrangeRect);
                        Assert(panel.TotalCreatedContainerCount == initialCreated && panel.PooledContainerCount == initialPooled,
                            "Switching to smaller List C must keep warm pool intact without recreating containers");
                        Assert(panel.GetRealizedContainerAt(5) != null && panel.GetRealizedContainerAt(6) == null,
                            "GetRealizedContainerAt must return null for out-of-range collapsed pooled slots");

                        panel.SetItemsSource(listA, true);
                        panel.Measure(viewport);
                        panel.Arrange(arrangeRect);
                        Assert(panel.TotalCreatedContainerCount == initialCreated,
                            "Switching back to full List A must reuse every pooled container with 0 allocations");

                        // 3. ReleaseItemReferences must detach all real MediaItem refs via EmptyPoolSentinel while keeping warm pool alive
                        panel.ReleaseItemReferences();
                        Assert(panel.PooledContainerCount == initialPooled && panel.GetRealizedContainerAt(0) == null,
                            "ReleaseItemReferences must keep warm pool alive while hiding all slots");
                        for (int ci = 0; ci < panel.Children.Count; ci++)
                        {
                            System.Windows.Controls.ContentPresenter cp = panel.Children[ci] as System.Windows.Controls.ContentPresenter;
                            Assert(cp != null
                                && cp.Visibility == System.Windows.Visibility.Collapsed
                                && object.ReferenceEquals(cp.DataContext, MediaItem.EmptyPoolSentinel)
                                && object.ReferenceEquals(cp.Content, MediaItem.EmptyPoolSentinel),
                                "Released pooled ContentPresenter must be Collapsed and bound to MediaItem.EmptyPoolSentinel");
                        }

                        // 4. Rebinding after ReleaseItemReferences must STILL create 0 new containers!
                        panel.SetItemsSource(listB, true);
                        panel.Measure(viewport);
                        panel.Arrange(arrangeRect);
                        Assert(panel.TotalCreatedContainerCount == initialCreated && panel.GetRealizedContainerAt(0) != null,
                            "Rebinding after ReleaseItemReferences must immediately reuse the warm pool with 0 allocations");

                        // 5. Direct C# ThumbTileCard persistent pool (zero-binding fast path)
                        VirtualizingTilePanel fastPanel = new VirtualizingTilePanel();
                        fastPanel.CompactMode = true;
                        fastPanel.CardFactory = delegate { return new ThumbTileCard(true, null); };
                        fastPanel.SetItemsSource(listA, true);
                        fastPanel.Measure(viewport);
                        fastPanel.Arrange(arrangeRect);
                        int fastCreated = fastPanel.TotalCreatedContainerCount;
                        Assert(fastCreated > 0 && fastCreated < listA.Count,
                            "ThumbTileCard persistent pool must virtualize and create only viewport+buffer cards");
                        fastPanel.SetItemsSource(listB, true);
                        fastPanel.Measure(viewport);
                        fastPanel.Arrange(arrangeRect);
                        fastPanel.SetItemsSource(listC, true);
                        fastPanel.Measure(viewport);
                        fastPanel.Arrange(arrangeRect);
                        fastPanel.SetItemsSource(listA, true);
                        fastPanel.Measure(viewport);
                        fastPanel.Arrange(arrangeRect);
                        Assert(fastPanel.TotalCreatedContainerCount == fastCreated,
                            string.Format("ThumbTileCard pool must reuse every card across switches with 0 allocations (init={0}, after={1})", fastCreated, fastPanel.TotalCreatedContainerCount));
                        fastPanel.ReleaseItemReferences();
                        for (int ci = 0; ci < fastPanel.Children.Count; ci++)
                        {
                            ThumbTileCard tc = fastPanel.Children[ci] as ThumbTileCard;
                            Assert(tc != null && tc.BoundItem == null && tc.Visibility == System.Windows.Visibility.Collapsed,
                                "Released ThumbTileCard must detach MediaItem reference and collapse cleanly");
                        }

                        // 6. Direct C# VirtualizingListPanel persistent pool
                        VirtualizingListPanel listPanel = new VirtualizingListPanel();
                        listPanel.RowFactory = delegate { return new InspectorListRow(null); };
                        listPanel.ApplyColumnWidths(ListColumnLayoutHelper.Compute(1000.0, 1.0));
                        listPanel.SetItemsSource(listA, true);
                        listPanel.Measure(viewport);
                        listPanel.Arrange(arrangeRect);
                        int listCreated = listPanel.TotalCreatedRowCount;
                        Assert(listCreated > 0 && listCreated < listA.Count,
                            "VirtualizingListPanel must virtualize and create only viewport+buffer rows");
                        listPanel.SetItemsSource(listB, true);
                        listPanel.Measure(viewport);
                        listPanel.Arrange(arrangeRect);
                        listPanel.SetItemsSource(listC, true);
                        listPanel.Measure(viewport);
                        listPanel.Arrange(arrangeRect);
                        listPanel.SetItemsSource(listA, true);
                        listPanel.Measure(viewport);
                        listPanel.Arrange(arrangeRect);
                        Assert(listPanel.TotalCreatedRowCount == listCreated,
                            string.Format("VirtualizingListPanel must reuse rows across switches with 0 allocations (init={0}, after={1})", listCreated, listPanel.TotalCreatedRowCount));
                        listPanel.ReleaseItemReferences();
                        for (int ci = 0; ci < listPanel.Children.Count; ci++)
                        {
                            InspectorListRow lr = listPanel.Children[ci] as InspectorListRow;
                            Assert(lr != null && lr.BoundItem == null && lr.Visibility == System.Windows.Visibility.Collapsed,
                                "Released InspectorListRow must detach MediaItem reference and collapse cleanly");
                        }
                    }
                    catch (Exception ex)
                    {
                        t116StaErr = ex;
                    }
                });
                t116Sta.SetApartmentState(ApartmentState.STA);
                t116Sta.Start();
                t116Sta.Join();
                if (t116StaErr != null)
                    throw new Exception("[116] STA VirtualizingTilePanel test failed: " + t116StaErr.Message, t116StaErr);

                // ---------------------------------------------------------
                // 117. Cross-Thread PropertyChanged Marshaling (ThumbTileCard / InspectorListRow)
                //      & Decoupled Fast+Cut Worker Resilience Against UI Subscriber Exceptions
                // ---------------------------------------------------------
                Console.WriteLine("[117] Testing Cross-Thread PropertyChanged Marshaling & Decoupled Fast+Cut Worker Resilience...");
                {
                    Exception t117StaErr = null;
                    string t117Dir = Path.Combine(testRoot, "T117_CrossThreadFastCut");
                    Thread t117Sta = new Thread(delegate()
                    {
                        try
                        {
                            string srcA = Path.Combine(t117Dir, "srcA");
                            string dstA = Path.Combine(t117Dir, "dstA");
                            Directory.CreateDirectory(srcA);
                            Directory.CreateDirectory(dstA);

                            List<MediaItem> cutItems = new List<MediaItem>();
                            byte[] payload = new byte[256 * 1024];
                            for (int p = 0; p < payload.Length; p++) payload[p] = (byte)((p * 31 + 7) & 0xFF);
                            for (int idx = 0; idx < 5; idx++)
                            {
                                string fn = string.Format("DSC_595{0}.MOV", idx);
                                string fp = Path.Combine(srcA, fn);
                                payload[0] = (byte)idx;
                                File.WriteAllBytes(fp, payload);
                                cutItems.Add(new MediaItem
                                {
                                    SourcePath = fp,
                                    FileName = fn,
                                    Category = MediaCategories.H265,
                                    SizeBytes = payload.Length,
                                    IsSelected = true
                                });
                            }

                            // Bind live WPF ThumbTileCard and InspectorListRow on STA thread to items[0..1]
                            ThumbTileCard boundTile = new ThumbTileCard(false, null);
                            boundTile.BindItem(cutItems[0]);
                            InspectorListRow boundRow = new InspectorListRow(null);
                            boundRow.BindItem(cutItems[1]);

                            // 117a: Direct background-thread property mutations on bound UI containers must NEVER throw
                            Exception bgDirectErr = null;
                            Thread bgMutator = new Thread(delegate()
                            {
                                try
                                {
                                    cutItems[0].StatusBadge = "bg_probe_tile";
                                    cutItems[0].HasCopyError = true;
                                    cutItems[0].HasCopyError = false;
                                    cutItems[1].StatusBadge = "bg_probe_row";
                                    cutItems[1].HasCopyError = true;
                                    cutItems[1].HasCopyError = false;
                                }
                                catch (Exception exBg)
                                {
                                    bgDirectErr = exBg;
                                }
                            });
                            bgMutator.Start();
                            bgMutator.Join(5000);
                            Assert(bgDirectErr == null,
                                "[117a] Cross-thread PropertyChanged on bound ThumbTileCard/InspectorListRow must marshal safely without throwing: "
                                + (bgDirectErr != null ? bgDirectErr.ToString() : ""));

                            // 117b: Full decoupled SSD Fast+Cut pipeline with live bound ThumbTileCard + InspectorListRow
                            SafeCopier copier117 = new SafeCopier();
                            copier117.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Ssd; };
                            IngestRules rules117 = new IngestRules { KeepProtectedOnCut = true };
                            System.Threading.Tasks.Task<CopyExecutionResult> cutTask = System.Threading.Tasks.Task.Run(delegate
                            {
                                return copier117.Execute(cutItems, dstA, "", "cut", "buffered", false, rules117, CancellationToken.None, null, null);
                            });

                            System.Diagnostics.Stopwatch waitSw = System.Diagnostics.Stopwatch.StartNew();
                            while (!cutTask.IsCompleted && waitSw.ElapsedMilliseconds < 20000)
                            {
                                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
                                    System.Windows.Threading.DispatcherPriority.Background,
                                    new Action(delegate { }));
                                Thread.Sleep(10);
                            }
                            Assert(cutTask.IsCompleted, "[117b] Decoupled Fast+Cut with bound ThumbTileCard/InspectorListRow must not hang");
                            CopyExecutionResult cutRes117 = cutTask.GetAwaiter().GetResult();
                            Assert(cutRes117 != null && cutRes117.Succeeded && cutRes117.UsedDecoupledPipeline
                                && cutRes117.SuccessCount == 5 && cutRes117.ErrorCount == 0 && cutRes117.Entries.Count == 5,
                                string.Format("[117b] Expected Succeeded=True Decoupled=True Succ=5 Err=0 Entries=5, got Succeeded={0} Decoupled={1} Succ={2} Err={3} Entries={4}",
                                    cutRes117 != null && cutRes117.Succeeded, cutRes117 != null && cutRes117.UsedDecoupledPipeline,
                                    cutRes117 != null ? cutRes117.SuccessCount : -1, cutRes117 != null ? cutRes117.ErrorCount : -1,
                                    cutRes117 != null ? cutRes117.Entries.Count : -1));
                            Assert(Directory.GetFiles(srcA).Length == 0, "[117b] All 5 source files must be cleanly removed after Fast+Cut");
                            Assert(Directory.GetFiles(dstA, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                                "[117b] Zero .puddingpart leftovers permitted after decoupled Fast+Cut");

                            boundTile.ReleaseItem();
                            boundRow.ReleaseItem();

                            // 117c: Even if an external PropertyChanged subscriber throws unconditionally,
                            // SafeCopier decoupled Fast+Cut must NOT hang, drop counts, or leak .puddingpart files
                            string srcB = Path.Combine(t117Dir, "srcB");
                            string dstB = Path.Combine(t117Dir, "dstB");
                            Directory.CreateDirectory(srcB);
                            Directory.CreateDirectory(dstB);
                            List<MediaItem> hostileItems = new List<MediaItem>();
                            for (int idx = 0; idx < 5; idx++)
                            {
                                string fn = string.Format("HOSTILE_{0}.MOV", idx);
                                string fp = Path.Combine(srcB, fn);
                                payload[0] = (byte)(idx + 50);
                                File.WriteAllBytes(fp, payload);
                                MediaItem hi = new MediaItem
                                {
                                    SourcePath = fp,
                                    FileName = fn,
                                    Category = MediaCategories.H265,
                                    SizeBytes = payload.Length,
                                    IsSelected = true
                                };
                                hi.PropertyChanged += delegate { throw new InvalidOperationException("Simulated hostile UI subscriber"); };
                                hostileItems.Add(hi);
                            }
                            System.Threading.Tasks.Task<CopyExecutionResult> hostileTask = System.Threading.Tasks.Task.Run(delegate
                            {
                                return copier117.Execute(hostileItems, dstB, "", "cut", "buffered", false, rules117, CancellationToken.None, null, null);
                            });
                            Assert(hostileTask.Wait(15000), "[117c] SafeCopier must not hang when PropertyChanged subscriber throws");
                            CopyExecutionResult hostileRes = hostileTask.GetAwaiter().GetResult();
                            Assert(hostileRes != null && hostileRes.Succeeded && hostileRes.SuccessCount == 5
                                && hostileRes.ErrorCount == 0 && hostileRes.Entries.Count == 5,
                                "[117c] SafeCopier must finish all 5 files cleanly despite hostile PropertyChanged subscriber");
                            Assert(Directory.GetFiles(dstB, "*" + SafeCopier.TempPartSuffix, SearchOption.AllDirectories).Length == 0,
                                "[117c] Zero .puddingpart leftovers permitted");

                            // 117d: Scoped recovery/cleanup and system-folder filtering prevent drive-root stalls
                            Assert(SafeCopier.IsSkippableSystemDirectoryName(@"E:\System Volume Information")
                                && SafeCopier.IsSkippableSystemDirectoryName(@"E:\$RECYCLE.BIN")
                                && SafeCopier.IsSkippableSystemDirectoryName(@"E:\WindowsApps")
                                && !SafeCopier.IsSkippableSystemDirectoryName(@"E:\2026.12.13 珠海航展"),
                                "[117d] System directory filter must skip OS system folders without skipping normal project folders");

                            string t117ScopeDir = Path.Combine(t117Dir, "scopeTest");
                            string scopeH265 = Path.Combine(t117ScopeDir, "H265");
                            string scopeOther = Path.Combine(t117ScopeDir, "SteamLibrary");
                            Directory.CreateDirectory(scopeH265);
                            Directory.CreateDirectory(scopeOther);
                            File.WriteAllText(Path.Combine(scopeH265, "DSC_1.MOV.puddingpart"), "orphan");
                            File.WriteAllText(Path.Combine(scopeH265, "DSC_2.MOV.puddingbak"), "backup_data");
                            int rBaks, cParts, cStale;
                            SafeCopier.RecoverAndCleanupOrphanedTempFiles(
                                t117ScopeDir, null, CancellationToken.None, out rBaks, out cParts, out cStale);
                            Assert(rBaks == 1 && cParts == 1 && cStale == 0
                                && File.Exists(Path.Combine(scopeH265, "DSC_2.MOV"))
                                && !File.Exists(Path.Combine(scopeH265, "DSC_1.MOV.puddingpart")),
                                "[117d] Single-pass RecoverAndCleanupOrphanedTempFiles must recover .puddingbak and delete .puddingpart");
                        }
                        catch (Exception ex)
                        {
                            t117StaErr = ex;
                        }
                    });
                    t117Sta.SetApartmentState(ApartmentState.STA);
                    t117Sta.Start();
                    t117Sta.Join();
                    if (t117StaErr != null)
                        throw new Exception("[117] Cross-thread Fast+Cut test failed: " + t117StaErr.Message, t117StaErr);
                }

                // ---------------------------------------------------------
                // 118. DropOverlayStateController: Zero-Flicker Child Transitions +
                //      Esc / Caption-Bar / Fast-Exit / Watchdog Dismissal Guarantees
                // ---------------------------------------------------------
                Console.WriteLine("[118] Testing DropOverlayStateController Esc/Caption-Bar/Fast-Exit Dismissal & Watchdog...");
                {
                    DropOverlayStateController ctrl = new DropOverlayStateController();
                    Assert(!ctrl.IsVisible, "[118a] Initial overlay state must be hidden");

                    // Child A DragOver -> Child A DragLeave -> synchronous Child B DragEnter/DragOver:
                    // deferred hide from Child A must be superseded (zero flicker)
                    ctrl.OnDragActive(true);
                    Assert(ctrl.IsVisible, "[118b] Overlay must show on valid FileDrop DragOver");
                    int childLeaveGen = ctrl.BeginDeferredDragLeave();
                    ctrl.OnDragActive(true); // synchronous entry into Child B
                    bool didHideOnChildSwitch = ctrl.CompleteDeferredDragLeave(childLeaveGen);
                    Assert(!didHideOnChildSwitch && ctrl.IsVisible,
                        "[118b] Synchronous child-to-child DragLeave->DragOver must keep overlay visible without flicker");

                    // Mid-window Esc cancel, caption-bar exit (y~32), or fast flick out (x~85):
                    // DragLeave fires with no subsequent DragOver -> deferred hide MUST collapse overlay
                    int escLeaveGen = ctrl.BeginDeferredDragLeave();
                    bool didHideOnEsc = ctrl.CompleteDeferredDragLeave(escLeaveGen);
                    Assert(didHideOnEsc && !ctrl.IsVisible,
                        "[118c] Deferred DragLeave with no subsequent DragOver (Esc / caption bar / fast exit) must collapse overlay");

                    // Duplicate deferred completion after already hidden is a safe no-op
                    Assert(!ctrl.CompleteDeferredDragLeave(escLeaveGen),
                        "[118c] Stale deferred leave callback must be a safe no-op");

                    // Watchdog behavior: motionless drag held inside window stays visible;
                    // mouse button release, Escape key, or cursor outside window must trigger hide
                    ctrl.OnDragActive(true);
                    Assert(!ctrl.ShouldWatchdogHide(true, false, true),
                        "[118d] Watchdog must NOT hide overlay while drag mouse button is held stationary inside window");
                    Assert(ctrl.ShouldWatchdogHide(false, false, true),
                        "[118d] Watchdog MUST hide overlay if mouse button was released without Drop/DragLeave");
                    Assert(ctrl.ShouldWatchdogHide(true, true, true),
                        "[118d] Watchdog MUST hide overlay if Escape key is pressed mid-drag");
                    Assert(ctrl.ShouldWatchdogHide(true, false, false),
                        "[118d] Watchdog MUST hide overlay if cursor left window screen bounds");

                    // Drop / Deactivate / non-FileDrop drag must immediately clear overlay and invalidate pending leave tokens
                    int staleGen = ctrl.BeginDeferredDragLeave();
                    Assert(ctrl.OnDropOrCancel() && !ctrl.IsVisible,
                        "[118e] OnDropOrCancel must immediately collapse visible overlay");
                    Assert(!ctrl.CompleteDeferredDragLeave(staleGen),
                        "[118e] Deferred leave from before drop must not re-fire after OnDropOrCancel");
                    Assert(!ctrl.OnDragActive(false) && !ctrl.IsVisible,
                        "[118e] Disallowed drag (e.g. while copying) must keep overlay collapsed");
                }

                // ---------------------------------------------------------
                // 119. Per-Item Directory Creation / Path Error Isolation (Seq Fast+Cut & SSD Decoupled Strict+Cut)
                // ---------------------------------------------------------
                Console.WriteLine("[119] Testing Per-Item Directory Creation Isolation & Manifest Guarantee...");
                {
                    string[] t119Modes = new string[] { "buffered", "strict" };
                    StorageMediaKind[] t119Medias = new StorageMediaKind[] { StorageMediaKind.Hdd, StorageMediaKind.Ssd };
                    for (int mi = 0; mi < 2; mi++)
                    {
                        string t119Src = Path.Combine(testRoot, "t119_src_" + mi);
                        string t119Tgt = Path.Combine(testRoot, "t119_tgt_" + mi);
                        Directory.CreateDirectory(Path.Combine(t119Src, "JPG"));
                        Directory.CreateDirectory(Path.Combine(t119Src, "NEF"));
                        Directory.CreateDirectory(t119Tgt);
                        string f1 = Path.Combine(t119Src, @"JPG\A_GOOD.JPG");
                        string f2 = Path.Combine(t119Src, @"NEF\B_BLOCKED.NEF");
                        string f3 = Path.Combine(t119Src, @"JPG\C_GOOD.JPG");
                        File.WriteAllBytes(f1, Encoding.ASCII.GetBytes("T119_GOOD_1_" + mi));
                        File.WriteAllBytes(f2, Encoding.ASCII.GetBytes("T119_BLOCKED_2_" + mi));
                        File.WriteAllBytes(f3, Encoding.ASCII.GetBytes("T119_GOOD_3_" + mi));
                        // File named "NEF" blocks Directory.CreateDirectory(t119Tgt\NEF)
                        File.WriteAllText(Path.Combine(t119Tgt, "NEF"), "COLLISION_FILE");

                        List<MediaItem> t119Items = MediaScanner.Scan(t119Src, new IngestRules(), CancellationToken.None).Items;
                        t119Items = t119Items.OrderBy(x => x.FileName == "A_GOOD.JPG" ? 0 : (x.FileName == "B_BLOCKED.NEF" ? 1 : 2)).ToList();
                        SafeCopier c119 = new SafeCopier();
                        c119.DiagnosticTargetMediaOverride = p => t119Medias[mi];
                        CopyExecutionResult r119 = c119.Execute(t119Items, t119Tgt, null, "cut", t119Modes[mi], true, new IngestRules(), CancellationToken.None, null, null);
                        Assert(!r119.Succeeded && r119.SuccessCount == 2 && r119.ErrorCount == 1,
                            "[119] Single-item dir creation failure must isolate error without aborting sibling files (mode=" + t119Modes[mi] + ")");
                        Assert(r119.FailedItems.Count == 1 && r119.FailedItems[0].FileName == "B_BLOCKED.NEF",
                            "[119] Failed item must be recorded in FailedItems");
                        Assert(File.Exists(f2), "[119] Failed item source MUST remain intact on card");
                        Assert(File.Exists(Path.Combine(t119Tgt, @"JPG\A_GOOD.JPG")) && File.Exists(Path.Combine(t119Tgt, @"JPG\C_GOOD.JPG")),
                            "[119] Healthy sibling items before and after the failed dir must both complete");
                        Assert(!string.IsNullOrEmpty(r119.ReportPath) && File.Exists(r119.ReportPath),
                            "[119] Audit manifest MUST still be written even when one item fails directory creation");
                    }
                }

                // ---------------------------------------------------------
                // 120. Fast Mode + OverwriteVerified Forces Full SHA-256 Read-Back Verification
                // ---------------------------------------------------------
                Console.WriteLine("[120] Testing Fast Mode OverwriteVerified Forced SHA-256 Read-Back Verification...");
                {
                    StorageMediaKind[] t120Medias = new StorageMediaKind[] { StorageMediaKind.Hdd, StorageMediaKind.Ssd };
                    for (int mi = 0; mi < 2; mi++)
                    {
                        string t120Src = Path.Combine(testRoot, "t120_src_" + mi);
                        string t120Tgt = Path.Combine(testRoot, "t120_tgt_" + mi);
                        Directory.CreateDirectory(Path.Combine(t120Src, "JPG"));
                        Directory.CreateDirectory(Path.Combine(t120Tgt, "JPG"));
                        string ovrSrc = Path.Combine(t120Src, @"JPG\OVR_TARGET.JPG");
                        string newSrc = Path.Combine(t120Src, @"JPG\FRESH_NEW.JPG");
                        File.WriteAllBytes(ovrSrc, Encoding.ASCII.GetBytes("NEW_CONTENT_FOR_OVERWRITE_" + mi));
                        File.WriteAllBytes(newSrc, Encoding.ASCII.GetBytes("BRAND_NEW_FILE_CONTENT_" + mi));
                        File.WriteAllBytes(Path.Combine(t120Tgt, @"JPG\OVR_TARGET.JPG"), Encoding.ASCII.GetBytes("OLD_TARGET_CONTENT"));

                        List<MediaItem> t120Items = MediaScanner.Scan(t120Src, new IngestRules(), CancellationToken.None).Items;
                        SafeCopier c120 = new SafeCopier();
                        c120.DiagnosticTargetMediaOverride = p => t120Medias[mi];
                        IngestRules r120Rules = new IngestRules { DuplicatePolicy = DuplicateFilePolicy.OverwriteVerified };
                        CopyExecutionResult r120 = c120.Execute(t120Items, t120Tgt, null, "cut", "buffered", true, r120Rules, CancellationToken.None, null, null);
                        Assert(r120.Succeeded && r120.SuccessCount == 2, "[120] Fast+OverwriteVerified batch must succeed");
                        ManifestEntry ovrEntry = r120.Entries.First(e => e.RelPath.EndsWith("OVR_TARGET.JPG", StringComparison.OrdinalIgnoreCase));
                        ManifestEntry newEntry = r120.Entries.First(e => e.RelPath.EndsWith("FRESH_NEW.JPG", StringComparison.OrdinalIgnoreCase));
                        Assert(ovrEntry.Status == "MOVED_OVERWRITTEN",
                            "[120] OverwriteVerified in Fast Mode MUST force read-back verification (expected MOVED_OVERWRITTEN, got " + ovrEntry.Status + ")");
                        Assert(newEntry.Status == "MOVED_FAST_NO_READBACK",
                            "[120] Non-overwriting sibling in Fast Mode should still stay fast (got " + newEntry.Status + ")");
                    }
                }

                // ---------------------------------------------------------
                // 121. Failed Write Rolls Back batchWrittenPaths Reservation
                // ---------------------------------------------------------
                Console.WriteLine("[121] Testing Failed Write Rollback of batchWrittenPaths...");
                {
                    string t121Src1 = Path.Combine(testRoot, "t121_s1");
                    string t121Src2 = Path.Combine(testRoot, "t121_s2");
                    string t121Tgt = Path.Combine(testRoot, "t121_tgt");
                    Directory.CreateDirectory(Path.Combine(t121Src1, "JPG"));
                    Directory.CreateDirectory(Path.Combine(t121Src2, "JPG"));
                    string p1 = Path.Combine(t121Src1, @"JPG\SAME_NAME.JPG");
                    string p2 = Path.Combine(t121Src2, @"JPG\SAME_NAME.JPG");
                    File.WriteAllBytes(p1, Encoding.ASCII.GetBytes("CARD_1_FAILS"));
                    File.WriteAllBytes(p2, Encoding.ASCII.GetBytes("CARD_2_SUCCEEDS"));
                    List<MediaItem> t121Items = new List<MediaItem>();
                    t121Items.AddRange(MediaScanner.Scan(t121Src1, new IngestRules(), CancellationToken.None).Items);
                    t121Items.AddRange(MediaScanner.Scan(t121Src2, new IngestRules(), CancellationToken.None).Items);

                    SafeCopier c121 = new SafeCopier();
                    c121.DiagnosticTargetMediaOverride = p => StorageMediaKind.Hdd;
                    c121.DiagnosticSourceFaultInjector = p => p.StartsWith(t121Src1, StringComparison.OrdinalIgnoreCase)
                        ? new IOException("Simulated card 1 failure")
                        : null;
                    CopyExecutionResult r121 = c121.Execute(t121Items, t121Tgt, null, "copy", "strict", false,
                        new IngestRules { DuplicatePolicy = DuplicateFilePolicy.OverwriteVerified }, CancellationToken.None, null, null);
                    Assert(r121.ErrorCount == 1 && r121.SuccessCount == 1, "[121] Expected 1 failed + 1 succeeded");
                    Assert(File.Exists(Path.Combine(t121Tgt, @"JPG\SAME_NAME.JPG")) && !File.Exists(Path.Combine(t121Tgt, @"JPG\SAME_NAME_1.JPG")),
                        "[121] Failed item #1 must not poison base filename slot for item #2");
                }

                // ---------------------------------------------------------
                // 122. Orphan Recovery Restores .puddingbak / .nxbak & Cleans .puddingpart While Respecting .nxpart Isolation
                // ---------------------------------------------------------
                Console.WriteLine("[122] Testing .puddingbak/.nxbak Recovery & .puddingpart Cleanup...");
                {
                    string t122Dir = Path.Combine(testRoot, "t122_orphans");
                    Directory.CreateDirectory(t122Dir);
                    string origFile = Path.Combine(t122Dir, "RESTORE.NEF");
                    File.WriteAllText(origFile + SafeCopier.TempBackupSuffix, "PRECIOUS_BACKUP");
                    string origLegacy = Path.Combine(t122Dir, "LEGACY_RESTORE.NEF");
                    File.WriteAllText(origLegacy + SafeCopier.LegacyTempBackupSuffix, "LEGACY_BACKUP");
                    string pPart = Path.Combine(t122Dir, "BROKEN.NEF" + SafeCopier.TempPartSuffix);
                    string nxPart = Path.Combine(t122Dir, "OLD.NEF" + SafeCopier.LegacyTempPartSuffix);
                    File.WriteAllText(pPart, "PARTIAL_NEW");
                    File.WriteAllText(nxPart, "PARTIAL_LEGACY");

                    int rec122, clPart122, clBak122;
                    SafeCopier.RecoverAndCleanupOrphanedTempFiles(t122Dir, out rec122, out clPart122, out clBak122);
                    Assert(rec122 == 2 && clPart122 == 1 && clBak122 == 0,
                        string.Format("[122] Expected rec=2, parts=1, staleBak=0, got {0}/{1}/{2}", rec122, clPart122, clBak122));
                    Assert(File.Exists(origFile) && File.ReadAllText(origFile) == "PRECIOUS_BACKUP", "[122] .puddingbak must be restored");
                    Assert(File.Exists(origLegacy) && File.ReadAllText(origLegacy) == "LEGACY_BACKUP", "[122] .nxbak must be restored");
                    Assert(!File.Exists(pPart) && File.Exists(nxPart), "[122] .puddingpart must be cleaned while keeping legacy .nxpart isolated");
                }

                // ---------------------------------------------------------
                // 123. NormalizeDirForComparison Volume GUID Safety & NTFS Junction Overlap Block
                // ---------------------------------------------------------
                Console.WriteLine("[123] Testing Volume GUID Path Normalization & NTFS Junction Overlap Block...");
                {
                    string volGuidSample = @"\\?\Volume{11111111-2222-3333-4444-555555555555}\DCIM\100NIKON\";
                    string normVol = IngestPreflightValidator.NormalizeDirForComparison(volGuidSample);
                    Assert(string.Equals(normVol, @"\\?\Volume{11111111-2222-3333-4444-555555555555}\DCIM\100NIKON", StringComparison.OrdinalIgnoreCase),
                        "[123a] Volume GUID normalization must strip trailing slash without throwing (got " + normVol + ")");
                    string normVolRoot = IngestPreflightValidator.NormalizeDirForComparison(@"\\?\Volume{11111111-2222-3333-4444-555555555555}\");
                    Assert(string.Equals(normVolRoot, @"\\?\Volume{11111111-2222-3333-4444-555555555555}\", StringComparison.OrdinalIgnoreCase),
                        "[123a] Volume GUID root must keep trailing slash");

                    string t123Src = Path.Combine(testRoot, "t123_src");
                    string t123Junc = Path.Combine(testRoot, "t123_junc");
                    Directory.CreateDirectory(t123Src);
                    try
                    {
                        using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = string.Format("/c mklink /J \"{0}\" \"{1}\"", t123Junc, t123Src),
                            UseShellExecute = false,
                            CreateNoWindow = true
                        }))
                        {
                            if (p != null) p.WaitForExit(5000);
                        }
                        if (Directory.Exists(t123Junc))
                        {
                            Assert(IngestPreflightValidator.CheckPathOverlap(t123Src, t123Junc) == PathOverlapKind.Equal,
                                "[123b] NTFS Junction pointing to Source MUST be detected as PathOverlapKind.Equal");
                            Assert(IngestPreflightValidator.CheckPathOverlap(t123Src, Path.Combine(t123Junc, "FutureChild")) == PathOverlapKind.TargetInsideSource,
                                "[123b] Uncreated child inside NTFS Junction pointing to Source MUST be detected as TargetInsideSource");
                        }
                    }
                    finally
                    {
                        if (Directory.Exists(t123Junc))
                        {
                            try
                            {
                                using (System.Diagnostics.Process pDel = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                                {
                                    FileName = "cmd.exe",
                                    Arguments = string.Format("/c rmdir \"{0}\"", t123Junc),
                                    UseShellExecute = false,
                                    CreateNoWindow = true
                                }))
                                {
                                    if (pDel != null) pDel.WaitForExit(5000);
                                }
                            }
                            catch { }
                        }
                    }
                }

                // ---------------------------------------------------------
                // 124. Uncommitted Source Path Input Divergence Detection
                // ---------------------------------------------------------
                Console.WriteLine("[124] Testing Uncommitted Source Path Edit Divergence Detection...");
                {
                    string t124Dir = Path.Combine(testRoot, "T124_SourcePathDivergence");
                    string cardA = Path.Combine(t124Dir, "cardA");
                    string cardB = Path.Combine(t124Dir, "cardB");
                    Directory.CreateDirectory(cardA);
                    Directory.CreateDirectory(cardB);
                    string fileInA = Path.Combine(cardA, "DSC_A.JPG");
                    File.WriteAllBytes(fileInA, new byte[] { 1, 2, 3, 4 });

                    string[] singleA = new string[] { cardA };
                    string[] multiAB = new string[] { cardA, cardB };
                    string[] emptySrc = new string[0];

                    Assert(!IngestSourceEntry.IsSourceInputDiverged(cardA, cardA, singleA),
                        "[124a] Exact matching source path must not be diverged");
                    Assert(IngestSourceEntry.IsSourceInputDiverged(cardB, cardA, singleA),
                        "[124b] Switching text from cardA to cardB without rescan must be detected as diverged");
                    Assert(!IngestSourceEntry.IsSourceInputDiverged(cardA + "\\", cardA, singleA),
                        "[124c] Equivalent path with trailing slash must not trigger false divergence");
                    Assert(!IngestSourceEntry.IsSourceInputDiverged("\"" + cardA.ToUpperInvariant() + "\\\"", cardA, singleA),
                        "[124d] Quoted uppercase equivalent path must not trigger false divergence");
                    Assert(!IngestSourceEntry.IsSourceInputDiverged(fileInA, cardA, singleA),
                        "[124e] File directly inside active source root resolves to active root");
                    Assert(IngestSourceEntry.IsSourceInputDiverged("", cardA, singleA),
                        "[124f] Clearing source path box while cardA is loaded must be detected as diverged");
                    Assert(IngestSourceEntry.IsSourceInputDiverged(@"Z:\NonExistent\CardZ", cardA, singleA),
                        "[124g] Non-existent path edited over cardA must be detected as diverged");
                    Assert(IngestSourceEntry.IsSourceInputDiverged(cardA, "已选 2 源 · cardA + cardB", multiAB),
                        "[124h] Editing multi-source display text to single cardA must be detected as diverged");
                    Assert(!IngestSourceEntry.IsSourceInputDiverged("已选 2 源 · cardA + cardB", "已选 2 源 · cardA + cardB", multiAB),
                        "[124i] Unedited multi-source display text must not be diverged");
                    Assert(!IngestSourceEntry.IsSourceInputDiverged("", "", emptySrc),
                        "[124j] Empty box with no active sources must not be diverged");
                    Assert(IngestSourceEntry.IsSourceInputDiverged(cardB, "", emptySrc),
                        "[124k] Typing cardB when no active source is loaded must be detected as diverged");
                }

                // ---------------------------------------------------------
                // 125. Unwritable Primary & Secondary Target Write Probe & SafeCopier Early-Failure Hardening
                // ---------------------------------------------------------
                Console.WriteLine("[125] Testing Unwritable Target Write Probe & SafeCopier Early-Failure Hardening...");
                {
                    string t125Dir = Path.Combine(testRoot, "T125_UnwritableTargets");
                    string t125CardDir = Path.Combine(t125Dir, "Card\\DCIM\\100NIKON");
                    string okDir = Path.Combine(t125Dir, "WritableRoot");
                    string roPriDir = Path.Combine(t125Dir, "ReadOnlyPrimary");
                    string roSecDir = Path.Combine(t125Dir, "ReadOnlySecondary");
                    string blockingFile = Path.Combine(t125Dir, "occupied.txt");
                    Directory.CreateDirectory(t125CardDir);
                    Directory.CreateDirectory(okDir);
                    Directory.CreateDirectory(roPriDir);
                    Directory.CreateDirectory(roSecDir);
                    File.WriteAllText(blockingFile, "file_not_dir");

                    string src1 = Path.Combine(t125CardDir, "DSC_0001.JPG");
                    string src2 = Path.Combine(t125CardDir, "DSC_0002.JPG");
                    byte[] sampleJpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x55, 0xAA, 0xFF, 0xD9 };
                    File.WriteAllBytes(src1, sampleJpg);
                    File.WriteAllBytes(src2, sampleJpg);

                    string currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                    Action<string> denyWrite = delegate(string dir)
                    {
                        System.Security.AccessControl.DirectorySecurity ds = Directory.GetAccessControl(dir);
                        ds.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                            currentUser,
                            System.Security.AccessControl.FileSystemRights.Write,
                            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                            System.Security.AccessControl.PropagationFlags.None,
                            System.Security.AccessControl.AccessControlType.Deny));
                        Directory.SetAccessControl(dir, ds);
                    };
                    Action<string> clearDeny = delegate(string dir)
                    {
                        try
                        {
                            if (!Directory.Exists(dir)) return;
                            System.Security.AccessControl.DirectorySecurity ds = Directory.GetAccessControl(dir);
                            System.Security.AccessControl.AuthorizationRuleCollection rulesCol = ds.GetAccessRules(true, false, typeof(System.Security.Principal.NTAccount));
                            foreach (System.Security.AccessControl.FileSystemAccessRule r in rulesCol)
                            {
                                if (r.AccessControlType == System.Security.AccessControl.AccessControlType.Deny)
                                    ds.RemoveAccessRule(r);
                            }
                            Directory.SetAccessControl(dir, ds);
                        }
                        catch { }
                    };

                    try
                    {
                        denyWrite(roPriDir);
                        denyWrite(roSecDir);

                        // 125a: ProbeTargetDirectoryWritable on writable, unwritable, file-occupied, and invalid targets
                        string writableChild = Path.Combine(okDir, "12.29 WritableProject");
                        TargetWriteProbeResult pOk = IngestPreflightValidator.ProbeTargetDirectoryWritable(writableChild, "归档主目标盘");
                        Assert(pOk != null && pOk.CanWrite && !Directory.Exists(writableChild) && Directory.GetFileSystemEntries(okDir).Length == 0,
                            "[125a] Writable probe must succeed without creating real target dir or leaving probe files");

                        string unwritableChild = Path.Combine(roPriDir, "12.29 LockedProject");
                        TargetWriteProbeResult pRoSub = IngestPreflightValidator.ProbeTargetDirectoryWritable(unwritableChild, "归档主目标盘");
                        Assert(pRoSub != null && !pRoSub.CanWrite && !string.IsNullOrEmpty(pRoSub.ErrorSummary) && !string.IsNullOrEmpty(pRoSub.SystemError),
                            "[125a] Unwritable ancestor dir must fail probe with clear summary and system error");

                        TargetWriteProbeResult pRoDirect = IngestPreflightValidator.ProbeTargetDirectoryWritable(roPriDir, "归档主目标盘");
                        Assert(pRoDirect != null && !pRoDirect.CanWrite && !string.IsNullOrEmpty(pRoDirect.ErrorSummary),
                            "[125a] Existing unwritable direct-target dir must fail probe");

                        TargetWriteProbeResult pFileDirect = IngestPreflightValidator.ProbeTargetDirectoryWritable(blockingFile, "归档主目标盘");
                        TargetWriteProbeResult pFileParent = IngestPreflightValidator.ProbeTargetDirectoryWritable(Path.Combine(blockingFile, "Sub"), "归档主目标盘");
                        Assert(pFileDirect != null && !pFileDirect.CanWrite && pFileParent != null && !pFileParent.CanWrite,
                            "[125a] File-occupied target or ancestor path must fail write probe");

                        // 125b: SafeCopier.Execute Cut + Unwritable Primary -> must report ErrorCount=2, FailedItems=2, HasCopyError=true, and log reason
                        SafeCopier copier125 = new SafeCopier();
                        IngestRules rules125 = new IngestRules();
                        List<MediaItem> cutItems = new List<MediaItem>
                        {
                            new MediaItem { SourcePath = src1, SourceRoot = Path.Combine(t125Dir, "Card"), FileName = "DSC_0001.JPG", Category = MediaCategories.JPG, SizeBytes = sampleJpg.Length, IsSelected = true },
                            new MediaItem { SourcePath = src2, SourceRoot = Path.Combine(t125Dir, "Card"), FileName = "DSC_0002.JPG", Category = MediaCategories.JPG, SizeBytes = sampleJpg.Length, IsSelected = true }
                        };
                        List<string> logs125a = new List<string>();
                        CopyExecutionResult resCutPri = copier125.Execute(cutItems, unwritableChild, "", "cut", "strict", false, rules125, CancellationToken.None, null, delegate(string m) { logs125a.Add(m); });
                        Assert(resCutPri != null && !resCutPri.Succeeded && resCutPri.ErrorCount == 2 && resCutPri.FailedItems.Count == 2
                            && cutItems[0].HasCopyError && cutItems[1].HasCopyError
                            && !string.IsNullOrEmpty(resCutPri.ErrorMessage)
                            && File.Exists(src1) && File.Exists(src2),
                            string.Format("[125b] Unwritable primary cut must set Succeeded=False Err=2 FailedItems=2 and keep sources (got Succ={0} Err={1} Failed={2})",
                                resCutPri != null && resCutPri.Succeeded, resCutPri != null ? resCutPri.ErrorCount : -1, resCutPri != null ? resCutPri.FailedItems.Count : -1));
                        bool cutLogHasErr = false;
                        foreach (string l in logs125a) { if (l.Contains("无法创建归档目标目录")) cutLogHasErr = true; }
                        Assert(cutLogHasErr, "[125b] Unwritable primary early failure must emit error reason to log callback");

                        // 125c: SafeCopier.Execute Dual-Disk Copy + Writable Primary + Unwritable Secondary -> cleans empty primary dir, sets SecErr=2, FailedItems=2, and logs reason
                        List<MediaItem> dualItems = new List<MediaItem>
                        {
                            new MediaItem { SourcePath = src1, SourceRoot = Path.Combine(t125Dir, "Card"), FileName = "DSC_0001.JPG", Category = MediaCategories.JPG, SizeBytes = sampleJpg.Length, IsSelected = true },
                            new MediaItem { SourcePath = src2, SourceRoot = Path.Combine(t125Dir, "Card"), FileName = "DSC_0002.JPG", Category = MediaCategories.JPG, SizeBytes = sampleJpg.Length, IsSelected = true }
                        };
                        string dualPriDateDir = Path.Combine(okDir, "12.29 DualUnwritableSec");
                        string dualSecDateDir = Path.Combine(roSecDir, "12.29 DualUnwritableSec");
                        List<string> logs125b = new List<string>();
                        CopyExecutionResult resDualSec = copier125.Execute(dualItems, dualPriDateDir, dualSecDateDir, "copy", "strict", false, rules125, CancellationToken.None, null, delegate(string m) { logs125b.Add(m); });
                        Assert(resDualSec != null && !resDualSec.Succeeded && resDualSec.SecondaryErrorCount == 2 && resDualSec.FailedItems.Count == 2
                            && dualItems[0].HasCopyError && dualItems[1].HasCopyError
                            && !string.IsNullOrEmpty(resDualSec.ErrorMessage)
                            && !Directory.Exists(dualPriDateDir),
                            string.Format("[125c] Unwritable secondary dual-copy must set SecErr=2 FailedItems=2 and clean newly created empty primary dir (priExists={0} secErr={1} failed={2})",
                                Directory.Exists(dualPriDateDir), resDualSec != null ? resDualSec.SecondaryErrorCount : -1, resDualSec != null ? resDualSec.FailedItems.Count : -1));
                        bool secLogHasErr = false;
                        foreach (string l in logs125b) { if (l.Contains("无法创建副盘镜像目录")) secLogHasErr = true; }
                        Assert(secLogHasErr, "[125c] Unwritable secondary early failure must emit error reason to log callback");
                    }
                    finally
                    {
                        clearDeny(roPriDir);
                        clearDeny(roSecDir);
                    }
                }

                // ---------------------------------------------------------
                // 126. Same-Size Different-Content Pre-Match Guard & Aborted Manifest Status Reporting
                // ---------------------------------------------------------
                Console.WriteLine("[126] Testing Quick Overlap Fingerprint Guard & Aborted Manifest Status...");
                {
                    string t126Dir = Path.Combine(testRoot, "T126_OverlapAndAbortManifest");
                    string srcDir = Path.Combine(t126Dir, "Card");
                    string tgtDiffDir = Path.Combine(t126Dir, "TargetDiffContent");
                    string tgtSameDir = Path.Combine(t126Dir, "TargetSameContent");
                    Directory.CreateDirectory(srcDir);
                    Directory.CreateDirectory(Path.Combine(tgtDiffDir, "JPG"));
                    Directory.CreateDirectory(Path.Combine(tgtSameDir, "JPG"));

                    byte[] tenBytesSrc1 = Encoding.ASCII.GetBytes("SRC_FILE_1"); // 10 bytes
                    byte[] tenBytesSrc2 = Encoding.ASCII.GetBytes("SRC_FILE_2"); // 10 bytes
                    byte[] tenBytesDiff = Encoding.ASCII.GetBytes("DIFF_DATA!"); // 10 bytes, different content!
                    string t126s1 = Path.Combine(srcDir, "DSC_0001.JPG");
                    string t126s2 = Path.Combine(srcDir, "DSC_0002.JPG");
                    File.WriteAllBytes(t126s1, tenBytesSrc1);
                    File.WriteAllBytes(t126s2, tenBytesSrc2);
                    File.WriteAllBytes(Path.Combine(tgtDiffDir, "JPG", "DSC_0001.JPG"), tenBytesDiff);
                    File.WriteAllBytes(Path.Combine(tgtSameDir, "JPG", "DSC_0001.JPG"), tenBytesSrc1);

                    List<MediaItem> t126Sel = new List<MediaItem>
                    {
                        new MediaItem { SourcePath = t126s1, SourceRoot = srcDir, FileName = "DSC_0001.JPG", Category = MediaCategories.JPG, SizeBytes = tenBytesSrc1.Length, IsSelected = true },
                        new MediaItem { SourcePath = t126s2, SourceRoot = srcDir, FileName = "DSC_0002.JPG", Category = MediaCategories.JPG, SizeBytes = tenBytesSrc2.Length, IsSelected = true }
                    };

                    // 126a: Same name + same size (10B) + DIFFERENT content must NOT trigger false duplicate prompt
                    DuplicateArchivePromptInfo pDiff = TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                        t126Sel, tgtDiffDir, false, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                    Assert(pDiff != null && !pDiff.ShouldPrompt,
                        "[126a] Same-name same-size DIFFERENT-content file on target must NOT falsely trigger duplicate archive prompt");

                    // 126b: Same name + same size (10B) + IDENTICAL content MUST still trigger duplicate prompt
                    DuplicateArchivePromptInfo pSame = TargetDirectoryVerifier.EvaluateQuickOnDiskOverlapGuard(
                        t126Sel, tgtSameDir, false, null, DuplicateFilePolicy.SkipIdenticalRenameConflict);
                    Assert(pSame != null && pSame.ShouldPrompt && pSame.MatchedSelectedCount == 1,
                        "[126b] Same-name same-size IDENTICAL-content file on target must still trigger duplicate archive prompt");

                    // 126c: Abort before any file completes -> must NOT leave an empty 0-file manifest
                    string abortZeroDst = Path.Combine(t126Dir, "AbortZeroDst");
                    SafeCopier copier126 = new SafeCopier();
                    CancellationTokenSource preCancel126 = new CancellationTokenSource();
                    preCancel126.Cancel();
                    CopyExecutionResult resAbortZero = copier126.Execute(
                        t126Sel, abortZeroDst, "", "copy", "strict", false, new IngestRules(), preCancel126.Token, null, null);
                    Assert(resAbortZero != null && resAbortZero.WasAborted && string.IsNullOrEmpty(resAbortZero.ReportPath)
                        && Directory.GetFiles(abortZeroDst, "Pudding_校验清单_*", SearchOption.AllDirectories).Length == 0,
                        "[126c] Aborting before any file completes must not write a misleading empty 0-file manifest");

                    // 126d: Abort after 1 of 3 files completes -> partial manifest MUST explicitly mark manual abort & planned/remaining counts
                    string srcPartialDir = Path.Combine(t126Dir, "CardPartial");
                    string abortPartialDst = Path.Combine(t126Dir, "AbortPartialDst");
                    Directory.CreateDirectory(srcPartialDir);
                    byte[] payload126 = new byte[64 * 1024];
                    for (int k = 0; k < payload126.Length; k++) payload126[k] = (byte)((k * 17 + 3) & 0xFF);
                    List<MediaItem> partialItems = new List<MediaItem>();
                    for (int idx = 1; idx <= 3; idx++)
                    {
                        string fn = string.Format("PART_{0:00}.JPG", idx);
                        string fp = Path.Combine(srcPartialDir, fn);
                        payload126[0] = (byte)idx;
                        File.WriteAllBytes(fp, payload126);
                        partialItems.Add(new MediaItem
                        {
                            SourcePath = fp,
                            SourceRoot = srcPartialDir,
                            FileName = fn,
                            Category = MediaCategories.JPG,
                            SizeBytes = payload126.Length,
                            IsSelected = true
                        });
                    }
                    // Force sequential path (HDD) so cancelling on file #2 guarantees deterministic 1 completed + 2 aborted
                    copier126.DiagnosticTargetMediaOverride = delegate(string p) { return StorageMediaKind.Hdd; };
                    CancellationTokenSource midCancel126 = new CancellationTokenSource();
                    CopyExecutionResult resAbortPartial = copier126.Execute(
                        partialItems, abortPartialDst, "", "copy", "strict", false, new IngestRules(), midCancel126.Token,
                        delegate(CopyProgressSnapshot snap)
                        {
                            if (snap != null && snap.SuccessCount >= 1)
                                midCancel126.Cancel();
                        }, null);
                    Assert(resAbortPartial != null && resAbortPartial.WasAborted && resAbortPartial.SuccessCount >= 1
                        && !string.IsNullOrEmpty(resAbortPartial.ReportPath) && File.Exists(resAbortPartial.ReportPath),
                        "[126d] Aborting after >=1 file completed must retain partial manifest");
                    string abortManifestText = File.ReadAllText(resAbortPartial.ReportPath, Encoding.UTF8);
                    Assert(abortManifestText.Contains("（已手动中止）")
                        && abortManifestText.Contains("任务状态: 已由用户手动中止")
                        && abortManifestText.Contains("计划 3 项")
                        && abortManifestText.Contains("已中止未完成"),
                        "[126d] Partial aborted manifest must clearly state manual abort status and planned/remaining counts");
                }

                // ---------------------------------------------------------
                // 127. Strict Hierarchical MOV/MP4 Box Parsing & ProRes False-Positive Immunity
                // ---------------------------------------------------------
                Console.WriteLine("[127] Testing Strict MOV/MP4 Box Parsing & ProRes False-Positive Immunity...");
                {
                    string t127Dir = Path.Combine(testRoot, "T127_MovHierarchy");
                    Directory.CreateDirectory(t127Dir);

                    // Helper: build a realistic Nikon MOV with vide trak (+ optional colr), soun trak, non-video meta trak, and udta/NCDT(NCTG + NCM2 decoy bytes)
                    Func<string, bool, bool, byte[], byte[]> buildMovWithDecoyNcdt = delegate(string vidFcc, bool includeRealHlgColr, bool includeMetaTrakWithApco, byte[] ncm2DecoyBytes)
                    {
                        byte[] ftypPayload = new byte[12];
                        Encoding.ASCII.GetBytes("qt  ").CopyTo(ftypPayload, 0);
                        byte[] t127FtypBox = WrapBox("ftyp", ftypPayload);

                        List<byte[]> moovParts = new List<byte[]>();

                        // Video trak (hdlr=vide) with 86-byte VisualSampleEntry + optional colr child box
                        byte[] vHdlr = new byte[24];
                        WriteAscii(vHdlr, 8, "vide");
                        byte[] colrBox = new byte[0];
                        if (includeRealHlgColr)
                        {
                            byte[] colrPayload = new byte[]
                            {
                                (byte)'n', (byte)'c', (byte)'l', (byte)'x',
                                0x00, 0x09, // BT.2020 primaries
                                0x00, 0x12, // transfer = 18 (HLG)
                                0x00, 0x09, // BT.2020 matrix
                                0x80
                            };
                            colrBox = WrapBox("colr", colrPayload);
                        }
                        byte[] vEntryHead = new byte[86];
                        WriteBeU32(vEntryHead, 0, (uint)(86 + colrBox.Length));
                        WriteAscii(vEntryHead, 4, vidFcc);
                        WriteBeU16(vEntryHead, 32, 5376);
                        WriteBeU16(vEntryHead, 34, 3024);
                        byte[] vEntry = ConcatBytes(vEntryHead, colrBox);
                        byte[] vStsdPayload = ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, vEntry);
                        byte[] vTrak = WrapBox("trak", ConcatBytes(
                            WrapBox("tkhd", new byte[84]),
                            WrapBox("mdia", ConcatBytes(
                                WrapBox("mdhd", new byte[24]),
                                WrapBox("hdlr", vHdlr),
                                WrapBox("minf", WrapBox("stbl", WrapBox("stsd", vStsdPayload)))))));
                        moovParts.Add(vTrak);

                        // Audio trak (hdlr=soun)
                        byte[] aHdlr = new byte[24];
                        WriteAscii(aHdlr, 8, "soun");
                        byte[] aEntry = new byte[36];
                        WriteBeU32(aEntry, 0, 36u);
                        WriteAscii(aEntry, 4, "lpcm");
                        byte[] aStsdPayload = ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, aEntry);
                        byte[] aTrak = WrapBox("trak", ConcatBytes(
                            WrapBox("tkhd", new byte[84]),
                            WrapBox("mdia", ConcatBytes(
                                WrapBox("hdlr", aHdlr),
                                WrapBox("minf", WrapBox("stbl", WrapBox("stsd", aStsdPayload)))))));
                        moovParts.Add(aTrak);

                        // Optional non-video metadata trak (hdlr=meta) whose stsd FourCC happens to be 'apco'
                        if (includeMetaTrakWithApco)
                        {
                            byte[] mHdlr = new byte[24];
                            WriteAscii(mHdlr, 8, "meta");
                            byte[] mEntry = new byte[36];
                            WriteBeU32(mEntry, 0, 36u);
                            WriteAscii(mEntry, 4, "apco");
                            byte[] mStsdPayload = ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, mEntry);
                            byte[] mTrak = WrapBox("trak", ConcatBytes(
                                WrapBox("tkhd", new byte[84]),
                                WrapBox("mdia", ConcatBytes(
                                    WrapBox("hdlr", mHdlr),
                                    WrapBox("minf", WrapBox("stbl", WrapBox("stsd", mStsdPayload)))))));
                            moovParts.Add(mTrak);
                        }

                        // Nikon udta -> NCDT -> (NCTG + NCM2 with arbitrary compressed/decoy bytes)
                        byte[] nctgBox;
                        using (MemoryStream nctg = new MemoryStream())
                        {
                            byte[] mk = Encoding.ASCII.GetBytes("NIKON CORPORATION\0");
                            byte[] md = Encoding.ASCII.GetBytes("NIKON ZR\0");
                            AppendNctgTag(nctg, 0x0001u, 2, (ushort)mk.Length, mk);
                            AppendNctgTag(nctg, 0x0002u, 2, (ushort)md.Length, md);
                            AppendNctgTag(nctg, 0x0025u, 3, 1, MakeBeU16Bytes(10));
                            nctgBox = WrapBox("NCTG", nctg.ToArray());
                        }
                        byte[] ncm2Box = WrapBox("NCM2", ncm2DecoyBytes ?? new byte[16]);
                        byte[] t127UdtaBox = WrapBox("udta", WrapBox("NCDT", ConcatBytes(nctgBox, ncm2Box)));
                        moovParts.Add(t127UdtaBox);

                        return ConcatBytes(t127FtypBox, WrapBox("moov", ConcatBytes(moovParts.ToArray())), WrapBox("mdat", new byte[64]));
                    };

                    // 127a: H.265 (hvc1) MOV whose NCDT/NCM2 binary blob contains decoy 'apcn','apch','apcs','avc1', fake 'stsd'+'ap4h', and fake 'colr'+'nclx'(HLG=18), plus non-video meta trak with 'apco'
                    byte[] fakeStsdWithAp4h = WrapBox("stsd", ConcatBytes(
                        new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 },
                        WrapBox("ap4h", new byte[32])));
                    byte[] fakeColrHlg = WrapBox("colr", new byte[] { (byte)'n', (byte)'c', (byte)'l', (byte)'x', 0, 9, 0, 18, 0, 9, 0x80 });
                    byte[] decoyBlob = ConcatBytes(
                        Encoding.ASCII.GetBytes("RANDOM_JPEG_STREAM_apcn_apch_apcs_avc1_END"),
                        fakeStsdWithAp4h,
                        fakeColrHlg);
                    string h265DecoyPath = Path.Combine(t127Dir, "DSC_6343_DECOY.MOV");
                    File.WriteAllBytes(h265DecoyPath, buildMovWithDecoyNcdt("hvc1", false, true, decoyBlob));

                    // 127b: Real ProRes (apch) MOV whose NCDT/NCM2 contains decoy 'hvc1'/'avc1'
                    string proresRealPath = Path.Combine(t127Dir, "DSC_0109_PRORES.MOV");
                    File.WriteAllBytes(proresRealPath, buildMovWithDecoyNcdt("apch", false, false, Encoding.ASCII.GetBytes("DECOY_hvc1_hev1_avc1")));

                    // 127c: Audio-only MOV whose udta/meta contains 'apcn' and 'hvc1' strings
                    string audioDecoyPath = Path.Combine(t127Dir, "AUDIO_DECOY.MOV");
                    WriteH264TestMov(audioDecoyPath, null, 0, 0, 64, true, "lpcm", new DateTime(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc), 3u, "Comment apcn apch hvc1 avc1");

                    // 127d: Real H.265 HLG MOV with genuine colr(nclx, transfer=18) inside video stsd
                    string hlgRealPath = Path.Combine(t127Dir, "DSC_HLG.MOV");
                    File.WriteAllBytes(hlgRealPath, buildMovWithDecoyNcdt("hvc1", true, false, new byte[32]));

                    MovInspectionResult m127H265 = MediaMetadataParser.InspectMovMetadata(h265DecoyPath);
                    Assert(m127H265.VideoCodecs.Count == 1 && m127H265.VideoCodecs[0] == "hvc1"
                        && m127H265.Width == 5376 && m127H265.Height == 3024
                        && m127H265.CameraModel == "NIKON ZR" && m127H265.VideoBitDepth == 10
                        && string.IsNullOrEmpty(m127H265.ColorProfileLabel),
                        "[127a] H.265 MOV with ProRes/stsd/colr decoy bytes inside NCDT & meta track must report ONLY hvc1 (got: " + string.Join(",", m127H265.VideoCodecs.ToArray()) + ", color=" + m127H265.ColorProfileLabel + ")");

                    MovInspectionResult m127ProRes = MediaMetadataParser.InspectMovMetadata(proresRealPath);
                    Assert(m127ProRes.VideoCodecs.Count == 1 && m127ProRes.VideoCodecs[0] == "apch",
                        "[127b] Real ProRes MOV with hvc1/avc1 decoy bytes inside NCDT must report ONLY apch (got: " + string.Join(",", m127ProRes.VideoCodecs.ToArray()) + ")");

                    MovInspectionResult m127Audio = MediaMetadataParser.InspectMovMetadata(audioDecoyPath);
                    Assert(m127Audio.VideoCodecs.Count == 0,
                        "[127c] Audio-only MOV with apcn/hvc1/avc1 strings in udta must report 0 video codecs (got: " + string.Join(",", m127Audio.VideoCodecs.ToArray()) + ")");

                    MovInspectionResult m127Hlg = MediaMetadataParser.InspectMovMetadata(hlgRealPath);
                    Assert(m127Hlg.VideoCodecs.Count == 1 && m127Hlg.VideoCodecs[0] == "hvc1" && m127Hlg.ColorProfileLabel == "HLG",
                        "[127d] Genuine colr(nclx transfer=18) inside video VisualSampleEntry must still detect HLG");

                    ScanResult sr127 = MediaScanner.Scan(t127Dir, new IngestRules(), CancellationToken.None);
                    MediaItem it127H265 = null, it127ProRes = null, it127Audio = null;
                    foreach (MediaItem it in sr127.Items)
                    {
                        if (it.FileName == "DSC_6343_DECOY.MOV") it127H265 = it;
                        else if (it.FileName == "DSC_0109_PRORES.MOV") it127ProRes = it;
                        else if (it.FileName == "AUDIO_DECOY.MOV") it127Audio = it;
                    }
                    Assert(it127H265 != null && it127H265.Category == MediaCategories.H265
                        && it127H265.VideoCodec.IndexOf("hvc1", StringComparison.OrdinalIgnoreCase) >= 0
                        && it127H265.VideoCodec.IndexOf("apcn", StringComparison.OrdinalIgnoreCase) < 0,
                        "[127a] MediaScanner must classify decoy-polluted H.265 MOV as H265, NOT ProRes (got: " + (it127H265 != null ? it127H265.Category + " / " + it127H265.VideoCodec : "null") + ")");
                    Assert(it127ProRes != null && it127ProRes.Category == MediaCategories.ProRes,
                        "[127b] MediaScanner must classify genuine ProRes MOV as ProRes");
                    Assert(it127Audio != null && it127Audio.Category == MediaCategories.Other,
                        "[127c] MediaScanner must classify audio-only MOV with codec text in udta as Other");
                }

                // ---------------------------------------------------------
                // 128. Network/UNC Active-Source Disconnect Immunity & Physical Card Hot-Unplug/Swap
                // ---------------------------------------------------------
                Console.WriteLine("[128] Testing Network/UNC Source Disconnect Immunity & Card Hot-Unplug/Swap...");
                {
                    List<DriveSourceInfo> t128LocalOnlyDrives = new List<DriveSourceInfo>
                    {
                        new DriveSourceInfo { Path = @"C:\", DriveTypeText = "本地磁盘", IsNetworkDrive = false, VolumeSerialNumber = 0x1111u },
                        new DriveSourceInfo { Path = @"D:\", DriveTypeText = "本地磁盘", IsNetworkDrive = false, VolumeSerialNumber = 0x2222u }
                    };
                    Func<string, DriveType?> t128DriveTypes = delegate(string root)
                    {
                        if (string.Equals(root, @"Z:\", StringComparison.OrdinalIgnoreCase)) return DriveType.Network;
                        if (string.Equals(root, @"Y:\", StringComparison.OrdinalIgnoreCase)) return DriveType.Fixed;
                        if (string.Equals(root, @"E:\", StringComparison.OrdinalIgnoreCase)) return DriveType.Removable;
                        return DriveType.Fixed;
                    };
                    Func<string, bool> t128Exists = delegate(string p)
                    {
                        if (p.StartsWith(@"Y:\", StringComparison.OrdinalIgnoreCase)) return true; // virtual mount still accessible
                        if (p.StartsWith(@"E:\", StringComparison.OrdinalIgnoreCase)) return false; // card physically unplugged
                        return true;
                    };

                    // 128a: UNC network share is never in DriveInfo.GetDrives(), must NEVER be marked disconnected
                    bool t128Swap;
                    List<string> t128UncGone = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"\\192.168.1.10\NAS\Shoot_A" },
                        t128LocalOnlyDrives, null, out t128Swap, t128DriveTypes, t128Exists);
                    Assert(t128UncGone.Count == 0 && !t128Swap,
                        "[128a] UNC network share active source must NEVER be auto-cleared during background drive polling");

                    // 128b: Mapped network drive (Z:\, DriveType.Network) omitted from latestDrives AND even if in changedSerialRoots -> must NEVER be auto-cleared
                    HashSet<string> t128FakeNetSwap = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Z:" };
                    List<string> t128NetGone = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"Z:\Shoot_B", @"Z:\" },
                        t128LocalOnlyDrives, t128FakeNetSwap, out t128Swap, t128DriveTypes, delegate(string p) { return false; });
                    Assert(t128NetGone.Count == 0 && !t128Swap,
                        "[128b] Mapped network drive (DriveType.Network) must NEVER be auto-cleared even if missing from GetAvailableDrives or serial set");

                    // 128c: Third-party virtual/network mount reporting DriveType.Fixed omitted from latestDrives, but Directory.Exists == true -> must stay loaded
                    List<string> t128VirtGone = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"Y:\CloudShare\Shoot" },
                        t128LocalOnlyDrives, null, out t128Swap, t128DriveTypes, t128Exists);
                    Assert(t128VirtGone.Count == 0 && !t128Swap,
                        "[128c] Accessible virtual/mounted drive letter omitted from GetAvailableDrives must not be falsely cleared while Directory.Exists is true");

                    // 128d: Truly unplugged removable card (E:\ absent from latestDrives AND Directory.Exists == false) -> MUST be marked disconnected
                    List<string> t128CardGone = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"E:\DCIM\100NIKON" },
                        t128LocalOnlyDrives, null, out t128Swap, t128DriveTypes, t128Exists);
                    Assert(t128CardGone.Count == 1 && t128CardGone[0] == @"E:\DCIM\100NIKON" && !t128Swap,
                        "[128d] Physically unplugged removable card must still be detected as disconnected");

                    // 128e: Physical card hot-swap on same drive letter (E:\ still mounted, serial changed) -> MUST be marked swapped
                    List<DriveSourceInfo> t128WithE = new List<DriveSourceInfo>(t128LocalOnlyDrives);
                    t128WithE.Add(new DriveSourceInfo { Path = @"E:\", IsRemovable = true, IsNetworkDrive = false, VolumeSerialNumber = 0x9999u });
                    HashSet<string> t128SwapE = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "E:" };
                    List<string> t128CardSwapped = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"E:\DCIM\100NIKON" },
                        t128WithE, t128SwapE, out t128Swap, t128DriveTypes, delegate(string p) { return true; });
                    Assert(t128CardSwapped.Count == 1 && t128CardSwapped[0] == @"E:\DCIM\100NIKON" && t128Swap,
                        "[128e] Hot-swapped physical card on same drive letter must still trigger serial-swap reset");

                    // 128f: Mixed multi-source (UNC + mapped network Z:\ + unplugged E:\) -> ONLY unplugged E:\ removed
                    List<string> t128MixedGone = DriveService.EvaluateDisconnectedActiveSources(
                        new List<string> { @"\\192.168.1.10\NAS\Clip", @"Z:\Backup", @"E:\DCIM" },
                        t128LocalOnlyDrives, null, out t128Swap, t128DriveTypes, t128Exists);
                    Assert(t128MixedGone.Count == 1 && t128MixedGone[0] == @"E:\DCIM" && !t128Swap,
                        "[128f] Mixed multi-source must only remove unplugged physical card E:\\ while preserving UNC and mapped network sources");
                }

                Console.WriteLine("\n[ALL PASS] Every standalone Pudding Ingest regression test passed 100%!");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
            finally
            {
                try { if (Directory.Exists(testRoot)) Directory.Delete(testRoot, true); } catch { }
            }
        }

        private static byte[] BuildTestTiffWithMakeModel(string make, string model)
        {
            byte[] buf = new byte[2048];
            buf[0] = (byte)'I'; buf[1] = (byte)'I';
            buf[2] = 42; buf[3] = 0;
            WriteLeU32(buf, 4, 8);
            int ifd0Off = 8;
            int dataCursor = 256;
            WriteLeU16(buf, ifd0Off, 3);
            dataCursor = WriteTiffAsciiTag(buf, ifd0Off + 2 + 0 * 12, 0x010F, make ?? "", buf, dataCursor);
            dataCursor = WriteTiffAsciiTag(buf, ifd0Off + 2 + 1 * 12, 0x0110, model ?? "", buf, dataCursor);
            dataCursor = WriteTiffAsciiTag(buf, ifd0Off + 2 + 2 * 12, 0x0132, "2026:11:23 10:00:00", buf, dataCursor);
            byte[] trimmed = new byte[Math.Max(512, dataCursor + 16)];
            Buffer.BlockCopy(buf, 0, trimmed, 0, Math.Min(buf.Length, trimmed.Length));
            return trimmed;
        }

        private static byte[] BuildTestJpegWithMakeModel(string make, string model)
        {
            byte[] tiff = BuildTestTiffWithMakeModel(make, model);
            byte[] exifHeader = Encoding.ASCII.GetBytes("Exif\0\0");
            byte[] app1 = new byte[exifHeader.Length + tiff.Length];
            Buffer.BlockCopy(exifHeader, 0, app1, 0, exifHeader.Length);
            Buffer.BlockCopy(tiff, 0, app1, exifHeader.Length, tiff.Length);
            using (MemoryStream ms = new MemoryStream())
            {
                ms.WriteByte(0xFF); ms.WriteByte(0xD8);
                WriteJpegApp1(ms, app1);
                ms.WriteByte(0xFF); ms.WriteByte(0xDA);
                ms.WriteByte(0x00); ms.WriteByte(0x02);
                ms.WriteByte(0xFF); ms.WriteByte(0xD9);
                return ms.ToArray();
            }
        }

        private static byte[] MakeSyntheticMovWithQuickTimeMake(string videoFourcc, string qtMake)
        {
            byte[] ftypPayload = new byte[12];
            Encoding.ASCII.GetBytes("qt  ").CopyTo(ftypPayload, 0);
            byte[] ftypBox = WrapBox("ftyp", ftypPayload);

            byte[] vHdlr = new byte[16];
            Encoding.ASCII.GetBytes("vide").CopyTo(vHdlr, 8);
            byte[] vEntry = new byte[36];
            BitConverter.GetBytes(SwapU32(36)).CopyTo(vEntry, 0);
            Encoding.ASCII.GetBytes(videoFourcc).CopyTo(vEntry, 4);
            vEntry[32] = 0x07; vEntry[33] = 0x80;
            vEntry[34] = 0x04; vEntry[35] = 0x38;
            byte[] vStsdPayload = ConcatBytes(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 }, vEntry);
            byte[] vMdia = WrapBox("mdia", ConcatBytes(WrapBox("hdlr", vHdlr), WrapBox("minf", WrapBox("stbl", WrapBox("stsd", vStsdPayload)))));
            byte[] vTrak = WrapBox("trak", vMdia);

            // Build QuickTime udta -> ©mak international text atom: [4B size][0xA9 'm' 'a' 'k'][2B len][2B lang][UTF-8]
            byte[] makeBytes = Encoding.UTF8.GetBytes(qtMake ?? "");
            byte[] makBox = new byte[8 + 4 + makeBytes.Length];
            BitConverter.GetBytes(SwapU32((uint)makBox.Length)).CopyTo(makBox, 0);
            makBox[4] = 0xA9; makBox[5] = (byte)'m'; makBox[6] = (byte)'a'; makBox[7] = (byte)'k';
            makBox[8] = (byte)((makeBytes.Length >> 8) & 0xFF);
            makBox[9] = (byte)(makeBytes.Length & 0xFF);
            Buffer.BlockCopy(makeBytes, 0, makBox, 12, makeBytes.Length);
            byte[] udta = WrapBox("udta", makBox);

            byte[] moov = WrapBox("moov", ConcatBytes(vTrak, udta));
            byte[] mdat = WrapBox("mdat", new byte[1024]);
            return ConcatBytes(ftypBox, moov, mdat);
        }

        private static byte[] BuildTestTiffExifWithRating(
            string model, string lens, uint focalNum, uint fNumX10, uint fDen,
            uint expNum, uint expDen, ushort iso, ushort rating)
        {
            // Minimal little-endian TIFF with IFD0 (Model, ExifOffset, Rating 0x4746) and ExifIFD (Exposure, FNumber, ISO, FocalLength, LensModel)
            byte[] buf = new byte[4096];
            buf[0] = (byte)'I'; buf[1] = (byte)'I';
            buf[2] = 42; buf[3] = 0;
            WriteLeU32(buf, 4, 8); // IFD0 offset = 8

            int ifd0Off = 8;
            ushort ifd0Count = 4;
            WriteLeU16(buf, ifd0Off, ifd0Count);
            int exifIfdOff = 256;
            int dataCursor = 512;

            // Tag 0x0110 Model (ASCII)
            dataCursor = WriteTiffAsciiTag(buf, ifd0Off + 2 + 0 * 12, 0x0110, model, buf, dataCursor);
            // Tag 0x0132 DateTime (ASCII)
            dataCursor = WriteTiffAsciiTag(buf, ifd0Off + 2 + 1 * 12, 0x0132, "2026:11:14 10:20:30", buf, dataCursor);
            // Tag 0x4746 Rating (SHORT = 3)
            WriteTiffShortTag(buf, ifd0Off + 2 + 2 * 12, 0x4746, rating);
            // Tag 0x8769 ExifIFD pointer (LONG = 4)
            WriteTiffLongTag(buf, ifd0Off + 2 + 3 * 12, 0x8769, (uint)exifIfdOff);

            // ExifIFD
            ushort exifCount = 6;
            WriteLeU16(buf, exifIfdOff, exifCount);
            dataCursor = WriteTiffRationalTag(buf, exifIfdOff + 2 + 0 * 12, 0x829A, expNum, expDen, buf, dataCursor);
            dataCursor = WriteTiffRationalTag(buf, exifIfdOff + 2 + 1 * 12, 0x829D, fNumX10, fDen, buf, dataCursor);
            WriteTiffShortTag(buf, exifIfdOff + 2 + 2 * 12, 0x8827, iso);
            dataCursor = WriteTiffAsciiTag(buf, exifIfdOff + 2 + 3 * 12, 0x9003, "2026:11:14 10:20:30", buf, dataCursor);
            dataCursor = WriteTiffRationalTag(buf, exifIfdOff + 2 + 4 * 12, 0x920A, focalNum, 1, buf, dataCursor);
            dataCursor = WriteTiffAsciiTag(buf, exifIfdOff + 2 + 5 * 12, 0xA434, lens, buf, dataCursor);

            byte[] trimmed = new byte[Math.Max(1024, dataCursor + 16)];
            Buffer.BlockCopy(buf, 0, trimmed, 0, Math.Min(buf.Length, trimmed.Length));
            return trimmed;
        }

        private static byte[] BuildTestJpegWithExifAndXmp(
            string model, string lens, uint focalNum, uint fNumX10, uint fDen,
            uint expNum, uint expDen, ushort iso, ushort xmpRating)
        {
            byte[] tiff = BuildTestTiffExifWithRating(model, lens, focalNum, fNumX10, fDen, expNum, expDen, iso, 0);
            byte[] exifHeader = Encoding.ASCII.GetBytes("Exif\0\0");
            byte[] app1Exif = new byte[exifHeader.Length + tiff.Length];
            Buffer.BlockCopy(exifHeader, 0, app1Exif, 0, exifHeader.Length);
            Buffer.BlockCopy(tiff, 0, app1Exif, exifHeader.Length, tiff.Length);

            byte[] xmpNs = Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
            byte[] xmpBody = Encoding.UTF8.GetBytes("<x:xmpmeta><rdf:RDF><rdf:Description><xmp:Rating>" + xmpRating + "</xmp:Rating></rdf:Description></rdf:RDF></x:xmpmeta>");
            byte[] app1Xmp = new byte[xmpNs.Length + xmpBody.Length];
            Buffer.BlockCopy(xmpNs, 0, app1Xmp, 0, xmpNs.Length);
            Buffer.BlockCopy(xmpBody, 0, app1Xmp, xmpNs.Length, xmpBody.Length);

            using (MemoryStream ms = new MemoryStream())
            {
                ms.WriteByte(0xFF); ms.WriteByte(0xD8); // SOI
                WriteJpegApp1(ms, app1Exif);
                WriteJpegApp1(ms, app1Xmp);
                ms.WriteByte(0xFF); ms.WriteByte(0xDA); // SOS
                ms.WriteByte(0x00); ms.WriteByte(0x02);
                ms.WriteByte(0xFF); ms.WriteByte(0xD9); // EOI
                return ms.ToArray();
            }
        }

        private static void WriteJpegApp1(MemoryStream ms, byte[] payload)
        {
            int segLen = payload.Length + 2;
            ms.WriteByte(0xFF); ms.WriteByte(0xE1);
            ms.WriteByte((byte)((segLen >> 8) & 0xFF));
            ms.WriteByte((byte)(segLen & 0xFF));
            ms.Write(payload, 0, payload.Length);
        }

        private static int WriteTiffAsciiTag(byte[] buf, int entOff, ushort tag, string text, byte[] heap, int dataCursor)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text + "\0");
            WriteLeU16(buf, entOff, tag);
            WriteLeU16(buf, entOff + 2, 2); // ASCII
            WriteLeU32(buf, entOff + 4, (uint)bytes.Length);
            if (bytes.Length <= 4)
            {
                Buffer.BlockCopy(bytes, 0, buf, entOff + 8, bytes.Length);
                return dataCursor;
            }
            WriteLeU32(buf, entOff + 8, (uint)dataCursor);
            Buffer.BlockCopy(bytes, 0, heap, dataCursor, bytes.Length);
            return dataCursor + bytes.Length + (bytes.Length % 2);
        }

        private static int WriteTiffRationalTag(byte[] buf, int entOff, ushort tag, uint num, uint den, byte[] heap, int dataCursor)
        {
            WriteLeU16(buf, entOff, tag);
            WriteLeU16(buf, entOff + 2, 5); // RATIONAL
            WriteLeU32(buf, entOff + 4, 1);
            WriteLeU32(buf, entOff + 8, (uint)dataCursor);
            WriteLeU32(heap, dataCursor, num);
            WriteLeU32(heap, dataCursor + 4, den);
            return dataCursor + 8;
        }

        private static void WriteTiffShortTag(byte[] buf, int entOff, ushort tag, ushort val)
        {
            WriteLeU16(buf, entOff, tag);
            WriteLeU16(buf, entOff + 2, 3); // SHORT
            WriteLeU32(buf, entOff + 4, 1);
            WriteLeU16(buf, entOff + 8, val);
        }

        private static void WriteTiffLongTag(byte[] buf, int entOff, ushort tag, uint val)
        {
            WriteLeU16(buf, entOff, tag);
            WriteLeU16(buf, entOff + 2, 4); // LONG
            WriteLeU32(buf, entOff + 4, 1);
            WriteLeU32(buf, entOff + 8, val);
        }

        private static void WriteLeU16(byte[] b, int off, ushort v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
        }

        private static void WriteLeU32(byte[] b, int off, uint v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF);
            b[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static byte[] BuildSyntheticQuickTimeMov(
            string videoFourcc, int width, int height, uint frames,
            uint videoTimescale, uint videoDuration,
            bool includeAudio, bool float32Audio)
        {
            byte[] ftypPayload = new byte[12];
            WriteAscii(ftypPayload, 0, "qt  ");
            WriteBeU32(ftypPayload, 4, 0x20050300u);
            WriteAscii(ftypPayload, 8, "qt  ");
            byte[] ftyp = WrapQtBox("ftyp", ftypPayload);

            byte[] mdatPayload = new byte[4096];
            byte[] mdat = WrapQtBox("mdat", mdatPayload);

            // Video trak
            byte[] vTkhdPayload = new byte[84];
            WriteBeU32(vTkhdPayload, 76, (uint)(width << 16));
            WriteBeU32(vTkhdPayload, 80, (uint)(height << 16));
            byte[] vTkhd = WrapQtBox("tkhd", vTkhdPayload);

            byte[] vMdhdPayload = new byte[24];
            WriteBeU32(vMdhdPayload, 12, videoTimescale);
            WriteBeU32(vMdhdPayload, 16, videoDuration);
            byte[] vMdhd = WrapQtBox("mdhd", vMdhdPayload);

            byte[] vHdlrPayload = new byte[24];
            WriteAscii(vHdlrPayload, 8, "vide");
            byte[] vHdlr = WrapQtBox("hdlr", vHdlrPayload);

            byte[] vStsdPayload = new byte[86];
            WriteBeU32(vStsdPayload, 4, 1);
            WriteBeU32(vStsdPayload, 8, 78);
            WriteAscii(vStsdPayload, 12, videoFourcc);
            WriteBeU16(vStsdPayload, 40, (ushort)width);
            WriteBeU16(vStsdPayload, 42, (ushort)height);
            byte[] vStsd = WrapQtBox("stsd", vStsdPayload);

            byte[] vStszPayload = new byte[12];
            WriteBeU32(vStszPayload, 8, frames);
            byte[] vStsz = WrapQtBox("stsz", vStszPayload);

            byte[] vStbl = WrapQtBox("stbl", ConcatBytes(vStsd, vStsz));
            byte[] vMinf = WrapQtBox("minf", vStbl);
            byte[] vMdia = WrapQtBox("mdia", ConcatBytes(vMdhd, vHdlr, vMinf));
            byte[] vTrak = WrapQtBox("trak", ConcatBytes(vTkhd, vMdia));

            byte[] moovChildren = vTrak;
            if (includeAudio)
            {
                byte[] aTkhd = WrapQtBox("tkhd", new byte[84]);
                byte[] aMdhdPayload = new byte[24];
                WriteBeU32(aMdhdPayload, 12, 48000u);
                WriteBeU32(aMdhdPayload, 16, 48000u);
                byte[] aMdhd = WrapQtBox("mdhd", aMdhdPayload);

                byte[] aHdlrPayload = new byte[24];
                WriteAscii(aHdlrPayload, 8, "soun");
                byte[] aHdlr = WrapQtBox("hdlr", aHdlrPayload);

                byte[] aStsdPayload;
                if (float32Audio)
                {
                    aStsdPayload = new byte[72];
                    WriteBeU32(aStsdPayload, 4, 1);
                    WriteBeU32(aStsdPayload, 8, 64);
                    WriteAscii(aStsdPayload, 12, "lpcm");
                    WriteBeU16(aStsdPayload, 24, 2); // version 2
                    byte[] srBytes = BitConverter.GetBytes(48000.0);
                    Array.Reverse(srBytes);
                    Buffer.BlockCopy(srBytes, 0, aStsdPayload, 48, 8);
                    WriteBeU32(aStsdPayload, 56, 2u);
                    WriteBeU32(aStsdPayload, 64, 32u);
                    WriteBeU32(aStsdPayload, 68, 1u); // float flag
                }
                else
                {
                    aStsdPayload = new byte[44];
                    WriteBeU32(aStsdPayload, 4, 1);
                    WriteBeU32(aStsdPayload, 8, 36);
                    WriteAscii(aStsdPayload, 12, "in24");
                    WriteBeU16(aStsdPayload, 32, 2);
                    WriteBeU16(aStsdPayload, 34, 24);
                    WriteBeU32(aStsdPayload, 40, (48000u << 16));
                }

                byte[] aStbl = WrapQtBox("stbl", WrapQtBox("stsd", aStsdPayload));
                byte[] aMinf = WrapQtBox("minf", aStbl);
                byte[] aMdia = WrapQtBox("mdia", ConcatBytes(aMdhd, aHdlr, aMinf));
                byte[] aTrak = WrapQtBox("trak", ConcatBytes(aTkhd, aMdia));
                moovChildren = ConcatBytes(vTrak, aTrak);
            }

            byte[] mvhdPayload = new byte[100];
            WriteBeU32(mvhdPayload, 12, videoTimescale);
            WriteBeU32(mvhdPayload, 16, videoDuration);
            byte[] mvhd = WrapQtBox("mvhd", mvhdPayload);
            byte[] moov = WrapQtBox("moov", ConcatBytes(mvhd, moovChildren));
            return ConcatBytes(ftyp, mdat, moov);
        }

        private static byte[] WrapQtBox(string type, byte[] payload)
        {
            uint size = (uint)(8 + payload.Length);
            byte[] box = new byte[size];
            WriteBeU32(box, 0, size);
            WriteAscii(box, 4, type);
            Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
            return box;
        }

        private static void WriteAscii(byte[] b, int off, string s)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(s);
            Buffer.BlockCopy(bytes, 0, b, off, Math.Min(bytes.Length, b.Length - off));
        }

        private static void WriteBeU16(byte[] b, int off, ushort v)
        {
            b[off] = (byte)((v >> 8) & 0xFF);
            b[off + 1] = (byte)(v & 0xFF);
        }

        private static void WriteBeU32(byte[] b, int off, uint v)
        {
            b[off] = (byte)((v >> 24) & 0xFF);
            b[off + 1] = (byte)((v >> 16) & 0xFF);
            b[off + 2] = (byte)((v >> 8) & 0xFF);
            b[off + 3] = (byte)(v & 0xFF);
        }

        private static void WriteH264TestMov(
            string path,
            string videoFourcc,
            ushort width,
            ushort height,
            int mdatSizeBytes,
            bool audioTrackFirst,
            string audioFourcc,
            DateTime? mvhdCreationUtc,
            uint durationSeconds,
            string udtaText)
        {
            byte[] ftypPayload = new byte[12];
            WriteAscii(ftypPayload, 0, "mp42");
            WriteAscii(ftypPayload, 8, "isom");
            byte[] ftyp = WrapQtBox("ftyp", ftypPayload);

            List<byte[]> moovParts = new List<byte[]>();

            if (mvhdCreationUtc.HasValue)
            {
                DateTime qtEpoch = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                long qtSecs = (long)(mvhdCreationUtc.Value - qtEpoch).TotalSeconds;
                byte[] mvhdPayload = new byte[100];
                WriteBeU32(mvhdPayload, 4, (uint)qtSecs);
                WriteBeU32(mvhdPayload, 8, (uint)qtSecs);
                WriteBeU32(mvhdPayload, 12, 1000u);
                WriteBeU32(mvhdPayload, 16, durationSeconds * 1000u);
                moovParts.Add(WrapQtBox("mvhd", mvhdPayload));
            }

            byte[] audioTrak = null;
            if (!string.IsNullOrEmpty(audioFourcc))
            {
                byte[] aTkhd = WrapQtBox("tkhd", new byte[84]);
                byte[] aMdhd = WrapQtBox("mdhd", new byte[24]);
                byte[] aHdlrPayload = new byte[24];
                WriteAscii(aHdlrPayload, 8, "soun");
                byte[] aHdlr = WrapQtBox("hdlr", aHdlrPayload);
                byte[] aStsdPayload = new byte[44];
                WriteBeU32(aStsdPayload, 4, 1u);
                WriteBeU32(aStsdPayload, 8, 36u);
                WriteAscii(aStsdPayload, 12, audioFourcc);
                byte[] aStbl = WrapQtBox("stbl", WrapQtBox("stsd", aStsdPayload));
                byte[] aMinf = WrapQtBox("minf", aStbl);
                byte[] aMdia = WrapQtBox("mdia", ConcatBytes(aMdhd, aHdlr, aMinf));
                audioTrak = WrapQtBox("trak", ConcatBytes(aTkhd, aMdia));
            }

            byte[] videoTrak = null;
            if (!string.IsNullOrEmpty(videoFourcc))
            {
                byte[] vTkhd = WrapQtBox("tkhd", new byte[84]);
                byte[] vMdhd = WrapQtBox("mdhd", new byte[24]);
                byte[] vHdlrPayload = new byte[24];
                WriteAscii(vHdlrPayload, 8, "vide");
                byte[] vHdlr = WrapQtBox("hdlr", vHdlrPayload);
                byte[] vStsdPayload = new byte[94];
                WriteBeU32(vStsdPayload, 4, 1u);
                WriteBeU32(vStsdPayload, 8, 86u);
                WriteAscii(vStsdPayload, 12, videoFourcc);
                WriteBeU16(vStsdPayload, 22, 1);
                WriteBeU16(vStsdPayload, 40, width);
                WriteBeU16(vStsdPayload, 42, height);
                byte[] vStbl = WrapQtBox("stbl", WrapQtBox("stsd", vStsdPayload));
                byte[] vMinf = WrapQtBox("minf", vStbl);
                byte[] vMdia = WrapQtBox("mdia", ConcatBytes(vMdhd, vHdlr, vMinf));
                videoTrak = WrapQtBox("trak", ConcatBytes(vTkhd, vMdia));
            }

            if (audioTrackFirst)
            {
                if (audioTrak != null) moovParts.Add(audioTrak);
                if (videoTrak != null) moovParts.Add(videoTrak);
            }
            else
            {
                if (videoTrak != null) moovParts.Add(videoTrak);
                if (audioTrak != null) moovParts.Add(audioTrak);
            }

            if (!string.IsNullOrEmpty(udtaText))
            {
                byte[] textBytes = Encoding.ASCII.GetBytes(udtaText);
                byte[] metaBox = WrapQtBox("meta", textBytes);
                moovParts.Add(WrapQtBox("udta", metaBox));
            }

            byte[] moov = WrapQtBox("moov", ConcatBytes(moovParts.ToArray()));

            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(ftyp, 0, ftyp.Length);
                byte[] mdatHdr = new byte[8];
                WriteBeU32(mdatHdr, 0, (uint)(8 + mdatSizeBytes));
                WriteAscii(mdatHdr, 4, "mdat");
                fs.Write(mdatHdr, 0, 8);
                if (mdatSizeBytes > 0)
                {
                    fs.Seek(mdatSizeBytes - 1, SeekOrigin.Current);
                    fs.WriteByte(0);
                }
                fs.Write(moov, 0, moov.Length);
            }
        }

        private static byte[] MakeSyntheticSolidJpeg(int width, int height, byte r, byte g, byte b)
        {
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int off = y * stride + x * 4;
                    pixels[off] = b;
                    pixels[off + 1] = g;
                    pixels[off + 2] = r;
                    pixels[off + 3] = 255;
                }
            }
            System.Windows.Media.Imaging.BitmapSource bmp = System.Windows.Media.Imaging.BitmapSource.Create(
                width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, stride);
            bmp.Freeze();
            System.Windows.Media.Imaging.JpegBitmapEncoder enc = new System.Windows.Media.Imaging.JpegBitmapEncoder();
            enc.QualityLevel = 88;
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (MemoryStream ms = new MemoryStream())
            {
                enc.Save(ms);
                return ms.ToArray();
            }
        }

        private static byte[] MakeSyntheticRotatedMovWithNcdt(string videoFourcc, ushort width, ushort height, int rotDeg, byte[] embeddedJpeg)
        {
            byte[] ftypPayload = new byte[12];
            WriteAscii(ftypPayload, 0, "qt  ");
            byte[] ftyp = WrapQtBox("ftyp", ftypPayload);

            // tkhd version 0 payload = 84 bytes (box total = 92 bytes); matrix sits at payload offset 40 (= box offset 48)
            byte[] tkhdPayload = new byte[84];
            uint a = 0x00010000u, b = 0u, c = 0u, d = 0x00010000u;
            if (rotDeg == 90) { a = 0u; b = 0x00010000u; c = 0xFFFF0000u; d = 0u; }
            else if (rotDeg == 180) { a = 0xFFFF0000u; b = 0u; c = 0u; d = 0xFFFF0000u; }
            else if (rotDeg == 270) { a = 0u; b = 0xFFFF0000u; c = 0x00010000u; d = 0u; }
            WriteBeU32(tkhdPayload, 40, a);
            WriteBeU32(tkhdPayload, 44, b);
            WriteBeU32(tkhdPayload, 52, c);
            WriteBeU32(tkhdPayload, 56, d);
            WriteBeU32(tkhdPayload, 72, 0x40000000u); // w = 1.0 in 2.30 fixed-point
            WriteBeU32(tkhdPayload, 76, ((uint)width) << 16);
            WriteBeU32(tkhdPayload, 80, ((uint)height) << 16);
            byte[] vTkhd = WrapQtBox("tkhd", tkhdPayload);

            byte[] vMdhd = WrapQtBox("mdhd", new byte[24]);
            byte[] vHdlrPayload = new byte[24];
            WriteAscii(vHdlrPayload, 8, "vide");
            byte[] vHdlr = WrapQtBox("hdlr", vHdlrPayload);

            byte[] vStsdPayload = new byte[94];
            WriteBeU32(vStsdPayload, 4, 1u);
            WriteBeU32(vStsdPayload, 8, 86u);
            WriteAscii(vStsdPayload, 12, videoFourcc);
            WriteBeU16(vStsdPayload, 22, 1);
            WriteBeU16(vStsdPayload, 40, width);
            WriteBeU16(vStsdPayload, 42, height);
            byte[] vStbl = WrapQtBox("stbl", WrapQtBox("stsd", vStsdPayload));
            byte[] vMinf = WrapQtBox("minf", vStbl);
            byte[] vMdia = WrapQtBox("mdia", ConcatBytes(vMdhd, vHdlr, vMinf));
            byte[] vTrak = WrapQtBox("trak", ConcatBytes(vTkhd, vMdia));

            byte[] ncm1 = WrapQtBox("NCM1", embeddedJpeg ?? new byte[0]);
            byte[] ncvw = WrapQtBox("NCVW", embeddedJpeg ?? new byte[0]);
            byte[] udta = WrapQtBox("udta", WrapQtBox("NCDT", ConcatBytes(ncm1, ncvw)));
            byte[] moov = WrapQtBox("moov", ConcatBytes(vTrak, udta));
            byte[] mdat = WrapQtBox("mdat", new byte[128]);
            return ConcatBytes(ftyp, moov, mdat);
        }

        private sealed class CountingReadStream : Stream
        {
            private readonly byte[] _data;
            private int _pos;
            public int ReadCallCount { get; private set; }
            public int MaxReadRequested { get; private set; }

            public CountingReadStream(byte[] data)
            {
                _data = data ?? new byte[0];
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return _data.Length; } }
            public override long Position
            {
                get { return _pos; }
                set { throw new NotSupportedException(); }
            }

            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count)
            {
                ReadCallCount++;
                if (count > MaxReadRequested) MaxReadRequested = count;
                int avail = _data.Length - _pos;
                if (avail <= 0) return 0;
                int take = Math.Min(count, avail);
                Buffer.BlockCopy(_data, _pos, buffer, offset, take);
                _pos += take;
                return take;
            }
        }

        private static void WriteTiffEntryLe(byte[] b, int off, ushort tag, ushort type, uint count, uint valOrOff)
        {
            WriteLeU16(b, off, tag);
            WriteLeU16(b, off + 2, type);
            WriteLeU32(b, off + 4, count);
            WriteLeU32(b, off + 8, valOrOff);
        }

        private static void WriteSyntheticSubIfdCropNef(
            string path,
            ushort orientation,
            ushort subRawW, ushort subRawH,
            ushort defaultCropW, ushort defaultCropH,
            ushort cropMode,
            ushort hsFullW, ushort hsFullH,
            ushort hsCropW, ushort hsCropH,
            uint focalMm, ushort focal35mm)
        {
            byte[] buf = new byte[2048];
            // Outer TIFF header (Little Endian, magic 42, IFD0 at 8)
            buf[0] = (byte)'I'; buf[1] = (byte)'I';
            WriteLeU16(buf, 2, 42);
            WriteLeU32(buf, 4, 8);

            // Layout offsets
            int ifd0Off = 8;
            int makeStrOff = 200;
            int modelStrOff = 232;
            int subIfd0Off = 300;
            int exifIfdOff = 500;
            int focalRatOff = 640;
            int mnOff = 700;

            WriteAscii(buf, makeStrOff, "NIKON CORPORATION\0");
            WriteAscii(buf, modelStrOff, "NIKON ZR\0");

            // IFD0: 7 entries (deliberately includes 160x120 thumbnail dims like real Nikon NEF!)
            WriteLeU16(buf, ifd0Off, 7);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 0 * 12, 0x0100, 3, 1, 160);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 1 * 12, 0x0101, 3, 1, 120);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 2 * 12, 0x010F, 2, 18, (uint)makeStrOff);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 3 * 12, 0x0110, 2, 9, (uint)modelStrOff);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 4 * 12, 0x0112, 3, 1, orientation);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 5 * 12, 0x014A, 4, 1, (uint)subIfd0Off);
            WriteTiffEntryLe(buf, ifd0Off + 2 + 6 * 12, 0x8769, 4, 1, (uint)exifIfdOff);

            // SubIFD0: NewSubfileType=0, ImageWidth, ImageLength, DefaultCropSize (2x SHORT packed inline)
            WriteLeU16(buf, subIfd0Off, 4);
            WriteTiffEntryLe(buf, subIfd0Off + 2 + 0 * 12, 0x00FE, 4, 1, 0);
            WriteTiffEntryLe(buf, subIfd0Off + 2 + 1 * 12, 0x0100, 4, 1, subRawW);
            WriteTiffEntryLe(buf, subIfd0Off + 2 + 2 * 12, 0x0101, 4, 1, subRawH);
            uint packedCrop = (uint)defaultCropW | ((uint)defaultCropH << 16);
            WriteTiffEntryLe(buf, subIfd0Off + 2 + 3 * 12, 0xC620, 3, 2, packedCrop);

            // ExifIFD: FocalLength (0x920A), MakerNote (0x927C), FocalLengthIn35mmFilm (0xA405)
            WriteLeU32(buf, focalRatOff, focalMm * 10u);
            WriteLeU32(buf, focalRatOff + 4, 10u);
            WriteLeU16(buf, exifIfdOff, 3);
            WriteTiffEntryLe(buf, exifIfdOff + 2 + 0 * 12, 0x920A, 5, 1, (uint)focalRatOff);
            WriteTiffEntryLe(buf, exifIfdOff + 2 + 1 * 12, 0x927C, 7, 128, (uint)mnOff);
            WriteTiffEntryLe(buf, exifIfdOff + 2 + 2 * 12, 0xA405, 3, 1, focal35mm);

            // Nikon MakerNote v3 at mnOff
            WriteAscii(buf, mnOff, "Nikon");
            buf[mnOff + 5] = 0; buf[mnOff + 6] = 2; buf[mnOff + 7] = 0x10; buf[mnOff + 8] = 0; buf[mnOff + 9] = 0;
            int mnBase = mnOff + 10;
            buf[mnBase] = (byte)'I'; buf[mnBase + 1] = (byte)'I';
            WriteLeU16(buf, mnBase + 2, 42);
            WriteLeU32(buf, mnBase + 4, 8);
            int mnIfdOff = mnBase + 8;
            int hsDataRel = 64; // relative to mnBase
            WriteLeU16(buf, mnIfdOff, 1);
            WriteTiffEntryLe(buf, mnIfdOff + 2, 0x001B, 3, 7, (uint)hsDataRel);
            int hsAbs = mnBase + hsDataRel;
            WriteLeU16(buf, hsAbs + 0, cropMode);
            WriteLeU16(buf, hsAbs + 2, hsFullW);
            WriteLeU16(buf, hsAbs + 4, hsFullH);
            WriteLeU16(buf, hsAbs + 6, hsCropW);
            WriteLeU16(buf, hsAbs + 8, hsCropH);
            WriteLeU16(buf, hsAbs + 10, 0);
            WriteLeU16(buf, hsAbs + 12, 0);

            File.WriteAllBytes(path, buf);
        }

        private static void AppendNctgTag(MemoryStream ms, uint tagId, ushort tagType, ushort count, byte[] payload)
        {
            byte[] hdr = new byte[8];
            BitConverter.GetBytes(SwapU32(tagId)).CopyTo(hdr, 0);
            hdr[4] = (byte)((tagType >> 8) & 0xFF);
            hdr[5] = (byte)(tagType & 0xFF);
            hdr[6] = (byte)((count >> 8) & 0xFF);
            hdr[7] = (byte)(count & 0xFF);
            ms.Write(hdr, 0, 8);
            if (payload != null && payload.Length > 0)
                ms.Write(payload, 0, payload.Length);
        }

        private static byte[] MakeBeU16Bytes(params ushort[] vals)
        {
            byte[] b = new byte[vals.Length * 2];
            for (int i = 0; i < vals.Length; i++)
            {
                b[i * 2] = (byte)((vals[i] >> 8) & 0xFF);
                b[i * 2 + 1] = (byte)(vals[i] & 0xFF);
            }
            return b;
        }

        private static byte[] MakeBeU32Bytes(params uint[] vals)
        {
            byte[] b = new byte[vals.Length * 4];
            for (int i = 0; i < vals.Length; i++)
                BitConverter.GetBytes(SwapU32(vals[i])).CopyTo(b, i * 4);
            return b;
        }

        private static byte[] BuildSyntheticNikonNctgVideo(
            string make, string model, ushort width, ushort height, uint fpsNum, uint fpsDen, ushort bitDepth,
            uint expNum, uint expDen, uint fNum, uint fDen, uint isoRec, uint flNum, uint flDen,
            string lensModel, uint[] lensSpecRationals, ushort isoStd, bool includeFxCrop, string picControlName)
        {
            byte[] ftypPayload = new byte[12];
            Encoding.ASCII.GetBytes("qt  ").CopyTo(ftypPayload, 0);
            byte[] ftypBox = WrapBox("ftyp", ftypPayload);

            // Minimal mvhd with 10s duration (timescale=1000, duration=10000)
            byte[] mvhd = new byte[100];
            BitConverter.GetBytes(SwapU32(1000u)).CopyTo(mvhd, 12);
            BitConverter.GetBytes(SwapU32(10000u)).CopyTo(mvhd, 16);

            using (MemoryStream nctg = new MemoryStream())
            {
                byte[] mkB = Encoding.ASCII.GetBytes((make ?? "") + "\0");
                AppendNctgTag(nctg, 0x0001u, 2, (ushort)mkB.Length, mkB);
                byte[] mdB = Encoding.ASCII.GetBytes((model ?? "") + "\0");
                AppendNctgTag(nctg, 0x0002u, 2, (ushort)mdB.Length, mdB);
                AppendNctgTag(nctg, 0x0016u, 5, 1, MakeBeU32Bytes(fpsNum, fpsDen));
                AppendNctgTag(nctg, 0x0022u, 3, 1, MakeBeU16Bytes(width));
                AppendNctgTag(nctg, 0x0023u, 3, 1, MakeBeU16Bytes(height));
                AppendNctgTag(nctg, 0x0025u, 3, 1, MakeBeU16Bytes(bitDepth));
                AppendNctgTag(nctg, 0x0110829Au, 5, 1, MakeBeU32Bytes(expNum, expDen));
                AppendNctgTag(nctg, 0x0110829Du, 5, 1, MakeBeU32Bytes(fNum, fDen));
                if (isoRec > 0)
                    AppendNctgTag(nctg, 0x01108832u, 4, 1, MakeBeU32Bytes(isoRec));
                if (isoStd > 0)
                    AppendNctgTag(nctg, 0x01108827u, 3, 1, MakeBeU16Bytes(isoStd));
                AppendNctgTag(nctg, 0x0110920Au, 5, 1, MakeBeU32Bytes(flNum, flDen));
                if (lensSpecRationals != null && lensSpecRationals.Length == 8)
                    AppendNctgTag(nctg, 0x0110A432u, 5, 4, MakeBeU32Bytes(lensSpecRationals));
                if (lensModel != null)
                {
                    byte[] lmB = Encoding.ASCII.GetBytes(lensModel + "\0");
                    AppendNctgTag(nctg, 0x0110A434u, 2, (ushort)lmB.Length, lmB);
                }
                if (includeFxCrop)
                    AppendNctgTag(nctg, 0x0200001Bu, 3, 7, MakeBeU16Bytes(6, 6064, 4040, 6064, 3416, 0, 312));
                if (!string.IsNullOrEmpty(picControlName))
                {
                    byte[] pc = new byte[32];
                    Encoding.ASCII.GetBytes("03110310").CopyTo(pc, 0);
                    Encoding.ASCII.GetBytes(picControlName).CopyTo(pc, 8);
                    AppendNctgTag(nctg, 0x02000023u, 7, (ushort)pc.Length, pc);
                }

                byte[] ncdt = WrapBox("NCDT", WrapBox("NCTG", nctg.ToArray()));
                byte[] moov = WrapBox("moov", ConcatBytes(WrapBox("mvhd", mvhd), WrapBox("udta", ncdt)));
                byte[] mdat = WrapBox("mdat", new byte[256]);
                return ConcatBytes(ftypBox, moov, mdat);
            }
        }
    }
}
