using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PuddingIngest.Core
{
    public class NefInspectionResult
    {
        public DateTime? ShootDateTime { get; set; }
        public bool HasSubSecTime { get; set; }
        public bool IsPixelShift { get; set; }
        public int PixelShiftTotal { get; set; }
        public bool IsFocusShift { get; set; }
        public string SeqGroupKey { get; set; }
        public string FocusMode { get; set; }
        public int ShootingMode { get; set; }
        public string CameraMake { get; set; }
        public string CameraModel { get; set; }
        public string LensModel { get; set; }
        public string FocalLengthText { get; set; }
        public double FocalLengthMm { get; set; }
        public int FocalLength35mm { get; set; }
        public string ImageAreaLabel { get; set; }
        public string ApertureText { get; set; }
        public string ShutterSpeedText { get; set; }
        public string IsoText { get; set; }
        public int StarRating { get; set; }
        public int ExifOrientation { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }

        public bool IsRotated90Or270
        {
            get { return ExifOrientation >= 5 && ExifOrientation <= 8; }
        }

        public int DisplayWidth
        {
            get
            {
                if (PixelWidth <= 0 || PixelHeight <= 0) return 0;
                return IsRotated90Or270 ? PixelHeight : PixelWidth;
            }
        }

        public int DisplayHeight
        {
            get
            {
                if (PixelWidth <= 0 || PixelHeight <= 0) return 0;
                return IsRotated90Or270 ? PixelWidth : PixelHeight;
            }
        }

        public bool IsPortraitHint
        {
            get
            {
                if (DisplayWidth > 0 && DisplayHeight > 0)
                    return DisplayHeight > DisplayWidth;
                return IsRotated90Or270;
            }
        }

        public NefInspectionResult()
        {
            SeqGroupKey = "";
            FocusMode = "";
            CameraMake = "";
            CameraModel = "";
            LensModel = "";
            FocalLengthText = "";
            ImageAreaLabel = "";
            ApertureText = "";
            ShutterSpeedText = "";
            IsoText = "";
            ExifOrientation = 1;
        }
    }

    public class MovInspectionResult
    {
        public List<string> VideoCodecs { get; set; }
        public DateTime? CreationTime { get; set; }
        public double DurationSeconds { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int EncodedWidth { get; set; }
        public int EncodedHeight { get; set; }
        public int RotationDegrees { get; set; }
        public double Fps { get; set; }
        public bool IsQuickTimeWrapped { get; set; }
        public string CameraMake { get; set; }
        public string CameraModel { get; set; }
        public string LensModel { get; set; }
        public string FocalLengthText { get; set; }
        public double FocalLengthMm { get; set; }
        public int FocalLength35mm { get; set; }
        public string ApertureText { get; set; }
        public string ShutterSpeedText { get; set; }
        public string IsoText { get; set; }
        public string ImageAreaLabel { get; set; }
        public string ColorProfileLabel { get; set; }
        public int VideoBitDepth { get; set; }
        public int NctgOrientation { get; set; }

        public bool IsPortrait
        {
            get { return Width > 0 && Height > 0 && Height > Width; }
        }

        public MovInspectionResult()
        {
            VideoCodecs = new List<string>();
            CameraMake = "";
            CameraModel = "";
            LensModel = "";
            FocalLengthText = "";
            ApertureText = "";
            ShutterSpeedText = "";
            IsoText = "";
            ImageAreaLabel = "";
            ColorProfileLabel = "";
        }
    }

    internal struct TiffTagEntry
    {
        public ushort Type;
        public uint Count;
        public byte[] RawBytes;
        public uint ValueOrOffset;
    }

    public static class MediaMetadataParser
    {
        private static readonly HashSet<string> ProResFourCCs = new HashSet<string>(StringComparer.Ordinal)
        {
            "apch", "apcn", "apcs", "apco", "ap4h", "ap4x", "aprn", "aprh"
        };

        private static readonly HashSet<string> H265FourCCs = new HashSet<string>(StringComparer.Ordinal)
        {
            "hvc1", "hev1", "dvh1"
        };

        private static readonly HashSet<string> H264FourCCs = new HashSet<string>(StringComparer.Ordinal)
        {
            "avc1", "avc3", "avc2", "avc4", "H264", "h264", "X264", "davc"
        };

        private static readonly Regex ExifDateTimeRegex = new Regex(
            @"(\d{4}):(\d{2}):(\d{2}) (\d{2}):(\d{2}):(\d{2})",
            RegexOptions.Compiled);

        private static readonly Regex XmpRatingElementRegex = new Regex(
            @"<(?:xmp|xap):Rating>\s*([0-5])\s*</(?:xmp|xap):Rating>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex XmpRatingAttrRegex = new Regex(
            @"(?:xmp|xap):Rating\s*=\s*[""']([0-5])[""']",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static int GetTiffTypeSize(ushort tiffType)
        {
            switch (tiffType)
            {
                case 1:
                case 2:
                case 6:
                case 7:
                    return 1;
                case 3:
                case 8:
                    return 2;
                case 4:
                case 9:
                case 11:
                    return 4;
                case 5:
                case 10:
                case 12:
                    return 8;
                default:
                    return 1;
            }
        }

        private static ushort ReadU16(byte[] buf, int off, bool littleEndian)
        {
            if (littleEndian)
                return (ushort)(buf[off] | (buf[off + 1] << 8));
            return (ushort)((buf[off] << 8) | buf[off + 1]);
        }

        private static uint ReadU32(byte[] buf, int off, bool littleEndian)
        {
            if (littleEndian)
                return (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));
            return (uint)((buf[off] << 24) | (buf[off + 1] << 16) | (buf[off + 2] << 8) | buf[off + 3]);
        }

        private static ulong ReadBE64(byte[] buf, int off)
        {
            ulong hi = ReadU32(buf, off, false);
            ulong lo = ReadU32(buf, off + 4, false);
            return (hi << 32) | lo;
        }

        public static bool IsProResCodec(string fourcc)
        {
            return !string.IsNullOrEmpty(fourcc) && ProResFourCCs.Contains(fourcc);
        }

        public static bool IsH265Codec(string fourcc)
        {
            return !string.IsNullOrEmpty(fourcc) && H265FourCCs.Contains(fourcc);
        }

        public static bool IsH264Codec(string fourcc)
        {
            return !string.IsNullOrEmpty(fourcc) && H264FourCCs.Contains(fourcc);
        }

        public static List<string> ReadMovVideoCodecs(string filePath)
        {
            return InspectMovMetadata(filePath, DateTime.MinValue).VideoCodecs;
        }

        public static MovInspectionResult InspectMovMetadata(string filePath)
        {
            return InspectMovMetadata(filePath, DateTime.MinValue);
        }

        public static MovInspectionResult InspectR3dMetadata(string filePath, DateTime fileLastWriteTime)
        {
            MovInspectionResult result = new MovInspectionResult();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return result;

            try
            {
                byte[] magic = new byte[12];
                int magicRead = 0;
                long fileSize = 0;
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    fileSize = fs.Length;
                    magicRead = fs.Read(magic, 0, Math.Min(12, (int)Math.Min(12, fileSize)));
                }
                if (magicRead < 8) return result;

                string head4 = Encoding.ASCII.GetString(magic, 0, 4);
                string box4 = Encoding.ASCII.GetString(magic, 4, 4);

                // Case 1: QuickTime-wrapped .R3D (Nikon ZR or renamed .NEV -> .R3D starting with ftyp/moov/mdat)
                if (head4 != "RED1" && head4 != "RED2" && box4 != "RED1" && box4 != "RED2" &&
                    (box4 == "ftyp" || box4 == "moov" || box4 == "mdat" || box4 == "free" || box4 == "wide" || box4 == "skip"))
                {
                    MovInspectionResult qt = InspectMovMetadata(filePath, fileLastWriteTime);
                    qt.IsQuickTimeWrapped = true;
                    return qt;
                }

                // Case 2: Native RED REDCODE RAW container ([4B BE size]["RED1"|"RED2"] or raw "RED1"|"RED2")
                if (box4 == "RED1" || box4 == "RED2" || head4 == "RED1" || head4 == "RED2")
                {
                    bool hasSizePrefix = (box4 == "RED1" || box4 == "RED2");
                    using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        int hdrReadLen = (int)Math.Min(4096L, fs.Length);
                        byte[] hdrBuf = new byte[hdrReadLen];
                        int got = 0;
                        while (got < hdrReadLen)
                        {
                            int n = fs.Read(hdrBuf, got, hdrReadLen - got);
                            if (n <= 0) break;
                            got += n;
                        }
                        if (got < hdrReadLen) Array.Resize(ref hdrBuf, got);

                        ParseNativeRedHeader(hdrBuf, hasSizePrefix, result);

                        // Walk bounded top-level R3D atoms to locate RDVO (frame table) for duration calculation
                        if (hasSizePrefix && result.Fps > 0.0)
                        {
                            int frameCount = TryReadRedRdvoFrameCount(fs, fileSize);
                            if (frameCount > 0)
                                result.DurationSeconds = frameCount / result.Fps;
                        }
                    }
                    result.VideoCodecs.Add("R3D");
                    return result;
                }
            }
            catch { }

            return result;
        }

        private static void ParseNativeRedHeader(byte[] buf, bool hasSizePrefix, MovInspectionResult result)
        {
            if (buf == null || buf.Length < 64) return;
            // Base offset shifts by -4 if the 4-byte atom size prefix is omitted
            int delta = hasSizePrefix ? 0 : -4;
            int wOff = 0x34 + delta;
            int hOff = 0x38 + delta;
            if (wOff >= 0 && hOff + 4 <= buf.Length)
            {
                uint w = ReadU32(buf, wOff, false);
                uint h = ReadU32(buf, hOff, false);
                if (w >= 256 && w <= 16384 && h >= 144 && h <= 12288)
                {
                    double aspect = (double)w / h;
                    if (aspect >= 0.4 && aspect <= 4.5)
                    {
                        result.Width = (int)w;
                        result.Height = (int)h;
                    }
                }
            }

            // Framerate rational (BE16 num / BE16 den): FFmpeg r3d_read_red1 uses 0x3E/0x40 (after 2B unknown2 at 0x3C),
            // fallback to 0x3C/0x3E for alternate RED revisions.
            int fpsOff1 = 0x3E + delta;
            int fpsOff2 = 0x3C + delta;
            double fps = TryReadRedFpsRational(buf, fpsOff1);
            if (fps <= 0.0)
                fps = TryReadRedFpsRational(buf, fpsOff2);
            if (fps > 0.0)
                result.Fps = fps;

            // Optional ASCII camera model tag inside header block (e.g. NIKON ZR / RED V-RAPTOR / RED KOMODO)
            string ascii = Encoding.ASCII.GetString(buf, 0, Math.Min(buf.Length, 2048));
            string[] knownPrefixes = new string[]
            {
                "NIKON ZR", "NIKON Z ", "RED V-RAPTOR", "RED KOMODO", "RED DSMC", "RED EPIC", "RED SCARLET", "RED ONE", "RED GEMINI", "RED MONSTRO", "RED HELIUM"
            };
            for (int i = 0; i < knownPrefixes.Length; i++)
            {
                int idx = ascii.IndexOf(knownPrefixes[i], StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    int end = idx;
                    while (end < ascii.Length && end - idx < 36 && ascii[end] >= 0x20 && ascii[end] < 0x7F)
                        end++;
                    string model = CleanPrintableMetadataString(ascii.Substring(idx, end - idx));
                    if (!string.IsNullOrEmpty(model))
                    {
                        result.CameraModel = model;
                        result.CameraMake = model.StartsWith("NIKON", StringComparison.OrdinalIgnoreCase) ? "NIKON" : "RED";
                        break;
                    }
                }
            }
        }

        private static double TryReadRedFpsRational(byte[] buf, int off)
        {
            if (buf == null || off < 0 || off + 4 > buf.Length) return 0.0;
            ushort num = ReadU16(buf, off, false);
            ushort den = ReadU16(buf, off + 2, false);
            if (num == 0 || den == 0) return 0.0;
            double fps = (double)num / den;
            if (fps >= 1.0 && fps <= 240.0)
                return fps;
            return 0.0;
        }

        private static int TryReadRedRdvoFrameCount(FileStream fs, long fileSize)
        {
            byte[] atomHdr = new byte[8];
            long pos = 0;
            int atoms = 0;
            while (pos + 8 <= fileSize && atoms < 128)
            {
                atoms++;
                fs.Position = pos;
                if (fs.Read(atomHdr, 0, 8) < 8) break;
                uint sz = ReadU32(atomHdr, 0, false);
                string tag = Encoding.ASCII.GetString(atomHdr, 4, 4);
                if (sz < 8 || pos + sz > fileSize) break;
                if (string.Equals(tag, "RDVO", StringComparison.OrdinalIgnoreCase))
                {
                    long payload = (long)sz - 8L;
                    if (payload >= 4)
                        return (int)(payload / 4L);
                }
                pos += sz;
            }
            return 0;
        }

        public static MovInspectionResult InspectMovMetadata(string filePath, DateTime fileLastWriteTime)
        {
            MovInspectionResult result = new MovInspectionResult();
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            const int maxTopLevelAtoms = 512;
            const int maxMoovPayloadBytes = 16 * 1024 * 1024;
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long fileSize = fs.Length;
                    long bytesRead = 0;
                    byte[] hdr = new byte[16];
                    int atomCount = 0;

                    while (bytesRead + 8 <= fileSize && atomCount < maxTopLevelAtoms)
                    {
                        atomCount++;
                        fs.Position = bytesRead;
                        if (fs.Read(hdr, 0, 8) < 8) break;
                        long atomSize = ReadU32(hdr, 0, false);
                        string atomType = Encoding.ASCII.GetString(hdr, 4, 4);
                        int headerLen = 8;

                        if (atomSize == 1)
                        {
                            if (fs.Read(hdr, 8, 8) < 8) break;
                            ulong extSize = ReadBE64(hdr, 8);
                            atomSize = (extSize > (ulong)long.MaxValue) ? long.MaxValue : (long)extSize;
                            headerLen = 16;
                        }
                        else if (atomSize == 0)
                        {
                            atomSize = fileSize - bytesRead;
                        }

                        if (atomSize < headerLen || atomSize > fileSize - bytesRead) break;

                        if (atomType == "moov")
                        {
                            long rawMoovPayloadLen = atomSize - headerLen;
                            bool moovTruncated = rawMoovPayloadLen > (long)maxMoovPayloadBytes;
                            int payloadLen = (int)Math.Min(rawMoovPayloadLen, (long)maxMoovPayloadBytes);
                            byte[] moovData = new byte[payloadLen];
                            int total = 0;
                            while (total < payloadLen)
                            {
                                int n = fs.Read(moovData, total, payloadLen - total);
                                if (n <= 0) break;
                                total += n;
                            }
                            if (total < payloadLen)
                            {
                                Array.Resize(ref moovData, total);
                                moovTruncated = true;
                            }

                            ParseMovMoovData(moovData, moovTruncated, fileLastWriteTime, result, found);
                            break;
                        }
                        else
                        {
                            bytesRead += atomSize;
                        }
                    }
                }
            }
            catch { }
            result.VideoCodecs = new List<string>(found);
            return result;
        }

        private static bool TryReadMovBox(
            byte[] buf,
            int pos,
            int end,
            bool allowTruncatedEnd,
            out string boxType,
            out int payloadStart,
            out int boxEnd)
        {
            boxType = null;
            payloadStart = 0;
            boxEnd = 0;
            if (buf == null || pos < 0 || end > buf.Length || pos + 8 > end)
                return false;

            uint size32 = ReadU32(buf, pos, false);
            boxType = Encoding.ASCII.GetString(buf, pos + 4, 4);
            int headerLen = 8;
            long fullSize = size32;

            if (size32 == 1u)
            {
                if (pos + 16 > end) return false;
                ulong extSize = ReadBE64(buf, pos + 8);
                if (extSize < 16UL) return false;
                headerLen = 16;
                fullSize = (extSize > (ulong)int.MaxValue) ? ((long)(end - pos) + 1L) : (long)extSize;
            }
            else if (size32 == 0u)
            {
                fullSize = (long)(end - pos);
            }

            if (fullSize < headerLen) return false;

            long rawEnd = (long)pos + fullSize;
            if (rawEnd > end)
            {
                if (!allowTruncatedEnd) return false;
                boxEnd = end;
            }
            else
            {
                boxEnd = (int)rawEnd;
            }

            payloadStart = pos + headerLen;
            return payloadStart <= boxEnd;
        }

        private static void ParseMovMoovData(
            byte[] moovData,
            bool moovTruncated,
            DateTime fileLastWriteTime,
            MovInspectionResult result,
            HashSet<string> found)
        {
            if (moovData == null || moovData.Length < 8) return;

            bool hasMvhd = false;
            bool foundVideoTrack = false;
            bool hasVideoTrackRotation = false;
            int videoTrackRotation = 0;
            int fallbackRotation = 0;
            uint videoSampleCount = 0;
            string videoNclxColorProfile = "";
            bool hasNikonNcdt = false;
            List<int> metaBoxStarts = new List<int>();
            List<int> metaBoxEnds = new List<int>();

            int pos = 0;
            int end = moovData.Length;
            int childGuard = 0;
            int trakCount = 0;

            while (pos + 8 <= end && childGuard < 512)
            {
                childGuard++;
                string boxType;
                int payloadStart;
                int boxEnd;
                if (!TryReadMovBox(moovData, pos, end, moovTruncated, out boxType, out payloadStart, out boxEnd))
                    break;

                if (boxType == "mvhd" && !hasMvhd)
                {
                    ParseMovMvhdBox(moovData, payloadStart, boxEnd, fileLastWriteTime, result);
                    hasMvhd = true;
                }
                else if (boxType == "trak")
                {
                    if (trakCount < 64)
                    {
                        trakCount++;
                        ParseMovTrakBox(
                            moovData,
                            payloadStart,
                            boxEnd,
                            moovTruncated,
                            result,
                            found,
                            ref foundVideoTrack,
                            ref hasVideoTrackRotation,
                            ref videoTrackRotation,
                            ref fallbackRotation,
                            ref videoSampleCount,
                            ref videoNclxColorProfile);
                    }
                }
                else if (boxType == "udta")
                {
                    bool foundNikonInUdta = TryParseNikonNcdtFromUdta(moovData, payloadStart, boxEnd, moovTruncated, result);
                    if (foundNikonInUdta)
                    {
                        hasNikonNcdt = true;
                    }
                    else
                    {
                        metaBoxStarts.Add(pos);
                        metaBoxEnds.Add(boxEnd);
                    }
                }
                else if (boxType == "meta" || boxType == "uuid")
                {
                    metaBoxStarts.Add(pos);
                    metaBoxEnds.Add(boxEnd);
                }

                if (boxEnd <= pos) break;
                pos = boxEnd;
            }

            if (!hasNikonNcdt && metaBoxStarts.Count > 0)
            {
                for (int i = 0; i < metaBoxStarts.Count; i++)
                {
                    ExtractNonNikonCameraMetadataInRange(moovData, metaBoxStarts[i], metaBoxEnds[i], result);
                }
            }

            // Detect ISO-BMFF colr(nclx/nclc) HLG (transfer_characteristics == 18) from video track stsd
            // when no camera-specific color profile (such as Nikon N-Log / Log3G10) was reported.
            if (string.IsNullOrEmpty(result.ColorProfileLabel) && !string.IsNullOrEmpty(videoNclxColorProfile))
                result.ColorProfileLabel = videoNclxColorProfile;

            // Normalize display Width / Height for portrait recordings using video track tkhd 3x3 matrix.
            result.EncodedWidth = result.Width;
            result.EncodedHeight = result.Height;
            int rotDeg = foundVideoTrack ? videoTrackRotation : fallbackRotation;
            if (rotDeg == 0 && result.NctgOrientation > 1)
            {
                if (result.NctgOrientation == 6) rotDeg = 90;
                else if (result.NctgOrientation == 3) rotDeg = 180;
                else if (result.NctgOrientation == 8) rotDeg = 270;
            }
            result.RotationDegrees = rotDeg;
            if ((rotDeg == 90 || rotDeg == 270) && result.Width > 0 && result.Height > 0)
            {
                int tmp = result.Width;
                result.Width = result.Height;
                result.Height = tmp;
            }

            // Fallback FPS estimate from video track stsz sampleCount / DurationSeconds when NCTG did not provide exact rational FPS
            if (result.Fps <= 0.0 && result.DurationSeconds > 0.05 && videoSampleCount > 0)
            {
                double estFps = videoSampleCount / result.DurationSeconds;
                if (estFps >= 1.0 && estFps <= 480.0)
                    result.Fps = estFps;
            }
        }

        private static void ParseMovMvhdBox(
            byte[] buf,
            int payloadStart,
            int boxEnd,
            DateTime fileLastWriteTime,
            MovInspectionResult result)
        {
            if (payloadStart + 20 > boxEnd) return;
            byte ver = buf[payloadStart];
            ulong creationSec = 0;
            uint timescale = 0;
            ulong durationUnits = 0;
            if (ver == 0 && payloadStart + 20 <= boxEnd)
            {
                creationSec = ReadU32(buf, payloadStart + 4, false);
                timescale = ReadU32(buf, payloadStart + 12, false);
                durationUnits = ReadU32(buf, payloadStart + 16, false);
            }
            else if (ver == 1 && payloadStart + 32 <= boxEnd)
            {
                creationSec = ReadBE64(buf, payloadStart + 4);
                timescale = ReadU32(buf, payloadStart + 20, false);
                durationUnits = ReadBE64(buf, payloadStart + 24);
            }
            if (timescale > 0 && durationUnits > 0)
                result.DurationSeconds = (double)durationUnits / timescale;
            if (creationSec > 0)
                result.CreationTime = ResolveMovCreationTime(creationSec, fileLastWriteTime);
        }

        private static void ParseMovTrakBox(
            byte[] buf,
            int trakPayloadStart,
            int trakEnd,
            bool allowTruncatedEnd,
            MovInspectionResult result,
            HashSet<string> found,
            ref bool foundVideoTrack,
            ref bool hasVideoTrackRotation,
            ref int videoTrackRotation,
            ref int fallbackRotation,
            ref uint videoSampleCount,
            ref string videoNclxColorProfile)
        {
            int trakRot = 0;
            string handlerType = null;
            bool hasVmhd = false;
            int stsdPayloadStart = -1;
            int stsdEnd = -1;
            uint stszSampleCount = 0;

            int pos = trakPayloadStart;
            int guard = 0;
            while (pos + 8 <= trakEnd && guard < 64)
            {
                guard++;
                string boxType;
                int payloadStart;
                int boxEnd;
                if (!TryReadMovBox(buf, pos, trakEnd, allowTruncatedEnd, out boxType, out payloadStart, out boxEnd))
                    break;

                if (boxType == "tkhd")
                {
                    trakRot = ReadRotationFromTkhdPayload(buf, payloadStart, boxEnd);
                }
                else if (boxType == "mdia")
                {
                    ParseMovMdiaBox(
                        buf,
                        payloadStart,
                        boxEnd,
                        allowTruncatedEnd,
                        ref handlerType,
                        ref hasVmhd,
                        ref stsdPayloadStart,
                        ref stsdEnd,
                        ref stszSampleCount);
                }

                if (boxEnd <= pos) break;
                pos = boxEnd;
            }

            bool isVideoTrack;
            if (!string.IsNullOrEmpty(handlerType))
            {
                isVideoTrack = string.Equals(handlerType, "vide", StringComparison.Ordinal);
            }
            else
            {
                isVideoTrack = hasVmhd || IsLikelyVideoStsd(buf, stsdPayloadStart, stsdEnd);
            }

            if (isVideoTrack)
            {
                foundVideoTrack = true;
                if (!hasVideoTrackRotation)
                {
                    hasVideoTrackRotation = true;
                    videoTrackRotation = trakRot;
                }
                if (videoSampleCount == 0 && stszSampleCount > 0 && stszSampleCount < 100000000u)
                    videoSampleCount = stszSampleCount;
                if (stsdPayloadStart >= 0 && stsdEnd > stsdPayloadStart)
                {
                    ParseVideoStsdBox(buf, stsdPayloadStart, stsdEnd, result, found, ref videoNclxColorProfile);
                }
            }
            else if (trakRot != 0 && fallbackRotation == 0)
            {
                fallbackRotation = trakRot;
            }
        }

        private static void ParseMovMdiaBox(
            byte[] buf,
            int mdiaPayloadStart,
            int mdiaEnd,
            bool allowTruncatedEnd,
            ref string handlerType,
            ref bool hasVmhd,
            ref int stsdPayloadStart,
            ref int stsdEnd,
            ref uint stszSampleCount)
        {
            int pos = mdiaPayloadStart;
            int guard = 0;
            while (pos + 8 <= mdiaEnd && guard < 64)
            {
                guard++;
                string boxType;
                int payloadStart;
                int boxEnd;
                if (!TryReadMovBox(buf, pos, mdiaEnd, allowTruncatedEnd, out boxType, out payloadStart, out boxEnd))
                    break;

                if (boxType == "hdlr" && payloadStart + 12 <= boxEnd)
                {
                    handlerType = Encoding.ASCII.GetString(buf, payloadStart + 8, 4);
                }
                else if (boxType == "minf")
                {
                    int mpos = payloadStart;
                    int mguard = 0;
                    while (mpos + 8 <= boxEnd && mguard < 64)
                    {
                        mguard++;
                        string mType;
                        int mPayloadStart;
                        int mEnd;
                        if (!TryReadMovBox(buf, mpos, boxEnd, allowTruncatedEnd, out mType, out mPayloadStart, out mEnd))
                            break;

                        if (mType == "vmhd")
                        {
                            hasVmhd = true;
                        }
                        else if (mType == "stbl")
                        {
                            int spos = mPayloadStart;
                            int sguard = 0;
                            while (spos + 8 <= mEnd && sguard < 64)
                            {
                                sguard++;
                                string sType;
                                int sPayloadStart;
                                int sEnd;
                                if (!TryReadMovBox(buf, spos, mEnd, allowTruncatedEnd, out sType, out sPayloadStart, out sEnd))
                                    break;

                                if (sType == "stsd" && stsdPayloadStart < 0)
                                {
                                    stsdPayloadStart = sPayloadStart;
                                    stsdEnd = sEnd;
                                }
                                else if (sType == "stsz" && stszSampleCount == 0 && sPayloadStart + 12 <= sEnd)
                                {
                                    stszSampleCount = ReadU32(buf, sPayloadStart + 8, false);
                                }

                                if (sEnd <= spos) break;
                                spos = sEnd;
                            }
                        }

                        if (mEnd <= mpos) break;
                        mpos = mEnd;
                    }
                }

                if (boxEnd <= pos) break;
                pos = boxEnd;
            }
        }

        private static bool IsLikelyVideoStsd(byte[] buf, int stsdPayloadStart, int stsdEnd)
        {
            if (stsdPayloadStart < 0 || stsdPayloadStart + 8 > stsdEnd) return false;
            uint entryCount = ReadU32(buf, stsdPayloadStart + 4, false);
            int pos = stsdPayloadStart + 8;
            int maxEntries = (int)Math.Min(entryCount, 8u);
            for (int i = 0; i < maxEntries; i++)
            {
                if (pos + 8 > stsdEnd) break;
                int entrySize = (int)ReadU32(buf, pos, false);
                if (entrySize < 8 || pos + entrySize > stsdEnd) break;
                string fcc = Encoding.GetEncoding("latin1").GetString(buf, pos + 4, 4);
                if (!string.IsNullOrEmpty(fcc) && !IsAudioOrTimecodeFourCC(fcc))
                {
                    if (ProResFourCCs.Contains(fcc) || H265FourCCs.Contains(fcc) || H264FourCCs.Contains(fcc))
                        return true;
                    if (entrySize >= 36 && pos + 36 <= stsdEnd)
                    {
                        int w = (buf[pos + 32] << 8) | buf[pos + 33];
                        int h = (buf[pos + 34] << 8) | buf[pos + 35];
                        if (w >= 64 && w <= 16384 && h >= 64 && h <= 16384)
                            return true;
                    }
                }
                pos += entrySize;
            }
            return false;
        }

        private static void ParseVideoStsdBox(
            byte[] buf,
            int stsdPayloadStart,
            int stsdEnd,
            MovInspectionResult result,
            HashSet<string> found,
            ref string videoNclxColorProfile)
        {
            if (stsdPayloadStart + 8 > stsdEnd) return;
            uint entryCount = ReadU32(buf, stsdPayloadStart + 4, false);
            int pos = stsdPayloadStart + 8;
            int maxEntries = (int)Math.Min(entryCount, 8u);
            for (int i = 0; i < maxEntries; i++)
            {
                if (pos + 8 > stsdEnd) break;
                int entrySize = (int)ReadU32(buf, pos, false);
                if (entrySize < 8 || pos + entrySize > stsdEnd) break;
                int entryEnd = pos + entrySize;
                string fcc = Encoding.GetEncoding("latin1").GetString(buf, pos + 4, 4);
                if (!string.IsNullOrEmpty(fcc) && !IsAudioOrTimecodeFourCC(fcc))
                {
                    bool knownVideo = ProResFourCCs.Contains(fcc) || H265FourCCs.Contains(fcc) || H264FourCCs.Contains(fcc);
                    if (entrySize >= 36 && pos + 36 <= entryEnd)
                    {
                        int w = (buf[pos + 32] << 8) | buf[pos + 33];
                        int h = (buf[pos + 34] << 8) | buf[pos + 35];
                        if (w >= 64 && w <= 16384 && h >= 64 && h <= 16384)
                        {
                            if (result.Width == 0 || knownVideo)
                            {
                                result.Width = w;
                                result.Height = h;
                            }
                        }
                    }
                    found.Add(fcc);

                    // Inspect child boxes inside VisualSampleEntry (fixed header = 86 bytes) for colr(nclx/nclc)
                    if (string.IsNullOrEmpty(videoNclxColorProfile) && entrySize >= 104 && pos + 86 < entryEnd)
                    {
                        string colr = DetectVisualEntryColrProfile(buf, pos + 86, entryEnd);
                        if (!string.IsNullOrEmpty(colr))
                            videoNclxColorProfile = colr;
                    }
                }
                pos = entryEnd;
            }
        }

        private static string DetectVisualEntryColrProfile(byte[] buf, int childStart, int entryEnd)
        {
            int pos = childStart;
            int guard = 0;
            while (pos + 8 <= entryEnd && guard < 64)
            {
                guard++;
                string boxType;
                int payloadStart;
                int boxEnd;
                if (!TryReadMovBox(buf, pos, entryEnd, false, out boxType, out payloadStart, out boxEnd))
                    break;

                if (boxType == "colr" && payloadStart + 8 <= boxEnd)
                {
                    if (buf[payloadStart] == (byte)'n' && buf[payloadStart + 1] == (byte)'c' &&
                        buf[payloadStart + 2] == (byte)'l' && (buf[payloadStart + 3] == (byte)'x' || buf[payloadStart + 3] == (byte)'c'))
                    {
                        ushort transfer = ReadU16(buf, payloadStart + 6, false);
                        if (transfer == 18) return "HLG";
                    }
                }

                if (boxEnd <= pos) break;
                pos = boxEnd;
            }
            return "";
        }

        private static bool TryParseNikonNcdtFromUdta(
            byte[] buf,
            int udtaPayloadStart,
            int udtaEnd,
            bool allowTruncatedEnd,
            MovInspectionResult result)
        {
            int pos = udtaPayloadStart;
            int guard = 0;
            while (pos + 8 <= udtaEnd && guard < 64)
            {
                guard++;
                string boxType;
                int payloadStart;
                int boxEnd;
                if (!TryReadMovBox(buf, pos, udtaEnd, allowTruncatedEnd, out boxType, out payloadStart, out boxEnd))
                    break;

                if (boxType == "NCDT")
                {
                    result.CameraMake = "NIKON";
                    int npos = payloadStart;
                    int nguard = 0;
                    while (npos + 8 <= boxEnd && nguard < 64)
                    {
                        nguard++;
                        string nType;
                        int nPayloadStart;
                        int nEnd;
                        if (!TryReadMovBox(buf, npos, boxEnd, allowTruncatedEnd, out nType, out nPayloadStart, out nEnd))
                            break;

                        if (nType == "NCTG")
                        {
                            ParseNikonNctgAtomRange(buf, nPayloadStart, nEnd, result);
                            return true;
                        }

                        if (nEnd <= npos) break;
                        npos = nEnd;
                    }
                    return true;
                }
                else if (boxType == "NCTG")
                {
                    result.CameraMake = "NIKON";
                    ParseNikonNctgAtomRange(buf, payloadStart, boxEnd, result);
                    return true;
                }

                if (boxEnd <= pos) break;
                pos = boxEnd;
            }
            return false;
        }

        public static int RotationDegreesToExifOrientation(int degrees)
        {
            int norm = ((degrees % 360) + 360) % 360;
            if (norm == 90) return 6;
            if (norm == 180) return 3;
            if (norm == 270) return 8;
            return 1;
        }

        public static int ReadQuickTimeVideoRotation(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return 0;
            try
            {
                MovInspectionResult info = InspectMovMetadata(filePath, DateTime.MinValue);
                return info != null ? info.RotationDegrees : 0;
            }
            catch
            {
                return 0;
            }
        }

        public static int ParseTkhdRotationMatrix(int aFixed, int bFixed, int cFixed, int dFixed)
        {
            double a = aFixed / 65536.0;
            double b = bFixed / 65536.0;
            double c = cFixed / 65536.0;
            double d = dFixed / 65536.0;

            double scaleX = Math.Sqrt(a * a + b * b);
            double scaleY = Math.Sqrt(c * c + d * d);
            if (scaleX < 0.01 || scaleY < 0.01)
                return 0;

            double na = a / scaleX;
            double nb = b / scaleX;
            // In QuickTime/MP4 display coordinates (+x right, +y down),
            // [x' y'] = [x y] * [[a, b], [c, d]] => CW rotation angle is atan2(b, a).
            double deg = Math.Atan2(nb, na) * (180.0 / Math.PI);
            int snapped = ((int)Math.Round(deg / 90.0) * 90) % 360;
            if (snapped < 0) snapped += 360;
            if (snapped == 90 || snapped == 180 || snapped == 270)
                return snapped;
            return 0;
        }

        private static int ReadRotationFromTkhdPayload(byte[] buf, int payloadStart, int boxEnd)
        {
            if (payloadStart >= boxEnd) return 0;
            byte version = buf[payloadStart];
            // Offset of 3x3 matrix from start of tkhd payload:
            // version 0: 40 bytes (48 from 8-byte box start); version 1: 52 bytes (60 from 8-byte box start).
            int matrixOff = payloadStart + (version == 1 ? 52 : 40);
            if (matrixOff + 36 > boxEnd || matrixOff + 36 > buf.Length)
                return 0;

            int aFixed = unchecked((int)ReadU32(buf, matrixOff, false));
            int bFixed = unchecked((int)ReadU32(buf, matrixOff + 4, false));
            int cFixed = unchecked((int)ReadU32(buf, matrixOff + 12, false));
            int dFixed = unchecked((int)ReadU32(buf, matrixOff + 16, false));
            return ParseTkhdRotationMatrix(aFixed, bFixed, cFixed, dFixed);
        }

        private static DateTime? ParseExifDateString(string dtStr)
        {
            if (string.IsNullOrEmpty(dtStr)) return null;
            Match m = ExifDateTimeRegex.Match(dtStr);
            if (!m.Success) return null;
            try
            {
                int y = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int mo = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int d = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                int h = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                int mi = int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture);
                int s = int.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture);
                if (y >= 2000 && y <= 2100)
                    return new DateTime(y, mo, d, h, mi, s);
            }
            catch { }
            return null;
        }

        private static void ParseNikonNctgAtomRange(byte[] moovData, int payloadStart, int boxEnd, MovInspectionResult result)
        {
            if (moovData == null || payloadStart < 0 || boxEnd > moovData.Length || payloadStart + 8 > boxEnd)
                return;
            int pos = payloadStart;
            int guard = 0;

            string lensSpecFallback = "";
            uint isoRecommended = 0;
            uint isoStandard = 0;
            uint isoMakerNote = 0;
            ushort cropMode = 0;
            int cropFullW = 0, cropFullH = 0, cropW = 0, cropH = 0;
            bool hasCropHiSpeed = false;

            while (pos + 8 <= boxEnd && guard < 512)
            {
                guard++;
                uint tagId = ReadU32(moovData, pos, false);
                ushort tagType = ReadU16(moovData, pos + 4, false);
                ushort count = ReadU16(moovData, pos + 6, false);
                int elemSize = GetTiffTypeSize(tagType);
                long dataLen = (long)count * elemSize;
                int valOff = pos + 8;
                if (dataLen < 0 || valOff + dataLen > boxEnd) break;

                if (tagId == 0x0001u && tagType == 2 && dataLen > 0)
                {
                    string mk = CleanPrintableMetadataString(Encoding.ASCII.GetString(moovData, valOff, (int)dataLen));
                    if (!string.IsNullOrEmpty(mk)) result.CameraMake = mk;
                }
                else if (tagId == 0x0002u && tagType == 2 && dataLen > 0)
                {
                    string md = CleanPrintableMetadataString(Encoding.ASCII.GetString(moovData, valOff, (int)dataLen));
                    if (!string.IsNullOrEmpty(md)) result.CameraModel = md;
                }
                else if (tagId == 0x0011u && tagType == 2 && dataLen >= 19)
                {
                    string dtStr = CleanPrintableMetadataString(Encoding.ASCII.GetString(moovData, valOff, (int)dataLen));
                    DateTime? parsedDt = ParseExifDateString(dtStr);
                    if (parsedDt.HasValue) result.CreationTime = parsedDt.Value;
                }
                else if (tagId == 0x0016u && tagType == 5 && dataLen >= 8)
                {
                    uint num = ReadU32(moovData, valOff, false);
                    uint den = ReadU32(moovData, valOff + 4, false);
                    if (num > 0 && den > 0)
                    {
                        double fps = (double)num / den;
                        if (fps >= 1.0 && fps <= 480.0)
                            result.Fps = fps;
                    }
                }
                else if (tagId == 0x0022u && tagType == 3 && dataLen >= 2 && result.Width == 0)
                {
                    int w = ReadU16(moovData, valOff, false);
                    if (w >= 64 && w <= 16384) result.Width = w;
                }
                else if (tagId == 0x0023u && tagType == 3 && dataLen >= 2 && result.Height == 0)
                {
                    int h = ReadU16(moovData, valOff, false);
                    if (h >= 64 && h <= 16384) result.Height = h;
                }
                else if (tagId == 0x0025u && tagType == 3 && dataLen >= 2)
                {
                    int bits = ReadU16(moovData, valOff, false);
                    if (bits >= 8 && bits <= 16) result.VideoBitDepth = bits;
                }
                else if (tagId == 0x01000112u && tagType == 3 && dataLen >= 2)
                {
                    int ori = ReadU16(moovData, valOff, false);
                    if (ori >= 1 && ori <= 8) result.NctgOrientation = ori;
                }
                else if (tagId == 0x0110829Au && tagType == 5 && dataLen >= 8)
                {
                    uint num = ReadU32(moovData, valOff, false);
                    uint den = ReadU32(moovData, valOff + 4, false);
                    string sh = FormatShutterSpeedFromRational(num, den);
                    if (!string.IsNullOrEmpty(sh)) result.ShutterSpeedText = sh;
                }
                else if (tagId == 0x0110829Du && tagType == 5 && dataLen >= 8)
                {
                    uint num = ReadU32(moovData, valOff, false);
                    uint den = ReadU32(moovData, valOff + 4, false);
                    string ap = FormatApertureFromRational(num, den);
                    if (!string.IsNullOrEmpty(ap)) result.ApertureText = ap;
                }
                else if (tagId == 0x01108832u)
                {
                    uint iso = ReadNctgUIntValue(moovData, valOff, tagType, (int)dataLen);
                    if (iso > 0 && iso <= 4096000u) isoRecommended = iso;
                }
                else if (tagId == 0x01108827u)
                {
                    uint iso = ReadNctgUIntValue(moovData, valOff, tagType, (int)dataLen);
                    if (iso > 0 && iso <= 4096000u) isoStandard = iso;
                }
                else if (tagId == 0x0110920Au && tagType == 5 && dataLen >= 8)
                {
                    uint num = ReadU32(moovData, valOff, false);
                    uint den = ReadU32(moovData, valOff + 4, false);
                    string fl = FormatFocalLengthFromRational(num, den);
                    if (!string.IsNullOrEmpty(fl))
                    {
                        result.FocalLengthText = fl;
                        if (den > 0) result.FocalLengthMm = (double)num / den;
                    }
                }
                else if (tagId == 0x0110A405u)
                {
                    uint fl35 = ReadNctgUIntValue(moovData, valOff, tagType, (int)dataLen);
                    if (fl35 > 0 && fl35 <= 5000u) result.FocalLength35mm = (int)fl35;
                }
                else if (tagId == 0x0110A432u && tagType == 5 && dataLen >= 32)
                {
                    lensSpecFallback = FormatLensSpecificationFromRationals(moovData, valOff, false);
                }
                else if (tagId == 0x0110A434u && tagType == 2 && dataLen > 0)
                {
                    string lm = ParseCleanAsciiSlice(moovData, valOff, (int)dataLen);
                    if (!string.IsNullOrEmpty(lm)) result.LensModel = lm;
                }
                else if (tagId == 0x02000002u && tagType == 3 && dataLen >= 4)
                {
                    ushort mnIso = ReadU16(moovData, valOff + 2, false);
                    if (mnIso > 0) isoMakerNote = mnIso;
                }
                else if (tagId == 0x0200001Bu && tagType == 3 && dataLen >= 10)
                {
                    hasCropHiSpeed = true;
                    cropMode = ReadU16(moovData, valOff, false);
                    cropFullW = ReadU16(moovData, valOff + 2, false);
                    cropFullH = ReadU16(moovData, valOff + 4, false);
                    cropW = ReadU16(moovData, valOff + 6, false);
                    cropH = ReadU16(moovData, valOff + 8, false);
                }
                else if (tagId == 0x02000023u && dataLen >= 28)
                {
                    // Nikon PictureControlData: 4-byte or 8-byte ASCII version prefix followed by null-terminated profile name (e.g. N-LOG, RWGLOG3G10)
                    string pcName = ParseNikonPictureControlName(moovData, valOff, (int)dataLen);
                    if (!string.IsNullOrEmpty(pcName)) result.ColorProfileLabel = pcName;
                }

                pos = valOff + (int)dataLen;
            }

            uint bestIso = isoRecommended > 0 ? isoRecommended : (isoStandard > 0 ? isoStandard : isoMakerNote);
            if (bestIso > 0)
                result.IsoText = "ISO " + bestIso.ToString(CultureInfo.InvariantCulture);

            if (string.IsNullOrEmpty(result.LensModel) && !string.IsNullOrEmpty(lensSpecFallback))
                result.LensModel = lensSpecFallback;

            if (hasCropHiSpeed && string.IsNullOrEmpty(result.ImageAreaLabel))
            {
                string area = DecodeNikonCropHiSpeedImageArea(
                    cropMode, cropFullW, cropFullH, cropW, cropH, result.FocalLengthMm, result.FocalLength35mm);
                if (!string.IsNullOrEmpty(area))
                    result.ImageAreaLabel = area;
            }
            if (string.IsNullOrEmpty(result.ImageAreaLabel) && result.FocalLengthMm > 0 && result.FocalLength35mm > 0)
            {
                result.ImageAreaLabel = ResolveImageAreaFallback(
                    result.CameraMake, result.CameraModel, result.FocalLengthMm, result.FocalLength35mm, result.Width, result.Height);
            }
        }

        private static uint ReadNctgUIntValue(byte[] buf, int valOff, ushort tagType, int dataLen)
        {
            if (buf == null || valOff < 0 || dataLen <= 0 || valOff + dataLen > buf.Length) return 0;
            if (tagType == 4 && dataLen >= 4) return ReadU32(buf, valOff, false);
            if (tagType == 3 && dataLen >= 2) return ReadU16(buf, valOff, false);
            if (dataLen >= 4) return ReadU32(buf, valOff, false);
            if (dataLen >= 2) return ReadU16(buf, valOff, false);
            return 0;
        }

        private static string ParseCleanAsciiSlice(byte[] buf, int offset, int length)
        {
            if (buf == null || offset < 0 || length <= 0 || offset + length > buf.Length) return "";
            int take = Math.Min(length, 160);
            byte[] slice = new byte[take];
            Buffer.BlockCopy(buf, offset, slice, 0, take);
            return ParseCleanAscii(slice);
        }

        private static string FormatLensSpecificationFromRationals(byte[] buf, int off, bool littleEndian)
        {
            if (buf == null || off < 0 || off + 32 > buf.Length) return "";
            uint n1 = ReadU32(buf, off, littleEndian), d1 = ReadU32(buf, off + 4, littleEndian);
            uint n2 = ReadU32(buf, off + 8, littleEndian), d2 = ReadU32(buf, off + 12, littleEndian);
            uint n3 = ReadU32(buf, off + 16, littleEndian), d3 = ReadU32(buf, off + 20, littleEndian);
            uint n4 = ReadU32(buf, off + 24, littleEndian), d4 = ReadU32(buf, off + 28, littleEndian);
            if (d1 == 0 || d2 == 0) return "";
            double minFl = (double)n1 / d1;
            double maxFl = (double)n2 / d2;
            if (minFl <= 0 || maxFl <= 0 || minFl > 2000 || maxFl > 2000) return "";

            string flPart = Math.Abs(minFl - maxFl) < 0.1
                ? FormatFocalNumber(minFl) + "mm"
                : string.Format(CultureInfo.InvariantCulture, "{0}-{1}mm", FormatFocalNumber(minFl), FormatFocalNumber(maxFl));

            if (d3 > 0 && n3 > 0)
            {
                double minF = (double)n3 / d3;
                double maxF = (d4 > 0 && n4 > 0) ? ((double)n4 / d4) : minF;
                if (minF > 0 && minF < 64)
                {
                    string fPart = Math.Abs(minF - maxF) < 0.05
                        ? ("f/" + FormatApertureNumber(minF))
                        : string.Format(CultureInfo.InvariantCulture, "f/{0}-{1}", FormatApertureNumber(minF), FormatApertureNumber(maxF));
                    return flPart + " " + fPart;
                }
            }
            return flPart;
        }

        private static string FormatFocalNumber(double val)
        {
            if (Math.Abs(val - Math.Round(val)) < 0.05)
                return string.Format(CultureInfo.InvariantCulture, "{0:0}", Math.Round(val));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.#}", val);
        }

        private static string FormatApertureNumber(double val)
        {
            if (Math.Abs(val - Math.Round(val)) < 0.05)
                return string.Format(CultureInfo.InvariantCulture, "{0:0}", Math.Round(val));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.#}", val);
        }

        private static string ParseNikonPictureControlName(byte[] buf, int valOff, int dataLen)
        {
            if (buf == null || valOff < 0 || dataLen < 12 || valOff + dataLen > buf.Length) return "";
            // v03xx (Z8/Z9/Z6III/ZR) starts with 8 ASCII digits (e.g. "03110310") followed by 20-byte name;
            // v01xx/v02xx starts with 4 ASCII digits (e.g. "0200") followed by 20-byte name.
            int nameOff = valOff + 4;
            bool eightDigits = true;
            for (int i = 0; i < 8; i++)
            {
                byte c = buf[valOff + i];
                if (c < (byte)'0' || c > (byte)'9') { eightDigits = false; break; }
            }
            if (eightDigits) nameOff = valOff + 8;
            int avail = Math.Min(20, (valOff + dataLen) - nameOff);
            if (avail <= 0) return "";
            string raw = ParseCleanAsciiSlice(buf, nameOff, avail);
            if (string.IsNullOrEmpty(raw)) return "";
            if (string.Equals(raw, "N-LOG", StringComparison.OrdinalIgnoreCase)) return "N-Log";
            if (string.Equals(raw, "RWGLOG3G10", StringComparison.OrdinalIgnoreCase)) return "Log3G10";
            return raw;
        }

        private static void ExtractNonNikonCameraMetadataInRange(byte[] moovData, int rangeStart, int rangeEnd, MovInspectionResult result)
        {
            if (moovData == null || result == null || rangeStart < 0 || rangeEnd > moovData.Length || rangeEnd - rangeStart < 12)
                return;

            // 1. QuickTime udta/ilst ©mak (0xA9 'm' 'a' 'k')
            if (string.IsNullOrEmpty(result.CameraMake))
            {
                string mak = ExtractQuickTimeTextAtom(moovData, rangeStart, rangeEnd, new byte[] { 0xA9, (byte)'m', (byte)'a', (byte)'k' });
                if (!string.IsNullOrEmpty(mak))
                    result.CameraMake = mak;
            }
            if (string.IsNullOrEmpty(result.CameraModel))
            {
                string mod = ExtractQuickTimeTextAtom(moovData, rangeStart, rangeEnd, new byte[] { 0xA9, (byte)'m', (byte)'o', (byte)'d' });
                if (!string.IsNullOrEmpty(mod))
                    result.CameraModel = mod;
            }

            // 2. QuickTime meta keys/ilst ("com.apple.quicktime.make" / "com.apple.quicktime.model")
            if (string.IsNullOrEmpty(result.CameraMake))
            {
                string qtMake = ExtractQuickTimeMdtaKeyValue(moovData, rangeStart, rangeEnd, "com.apple.quicktime.make");
                if (!string.IsNullOrEmpty(qtMake))
                    result.CameraMake = qtMake;
            }
            if (string.IsNullOrEmpty(result.CameraModel))
            {
                string qtModel = ExtractQuickTimeMdtaKeyValue(moovData, rangeStart, rangeEnd, "com.apple.quicktime.model");
                if (!string.IsNullOrEmpty(qtModel))
                    result.CameraModel = qtModel;
            }

            // 3. Sony / camera XML NonRealTimeMeta inside moov/uuid: <Device manufacturer="Sony" modelName="..."/>
            if (string.IsNullOrEmpty(result.CameraMake))
            {
                byte[] devSig = Encoding.ASCII.GetBytes("<Device");
                int devIdx = IndexOfBytes(moovData, devSig, rangeStart, rangeEnd);
                if (devIdx >= rangeStart)
                {
                    int scanLen = Math.Min(320, rangeEnd - devIdx);
                    string snippet = Encoding.UTF8.GetString(moovData, devIdx, scanLen);
                    Match mMake = Regex.Match(snippet, @"manufacturer\s*=\s*""([^""]{1,40})""", RegexOptions.IgnoreCase);
                    if (mMake.Success)
                        result.CameraMake = mMake.Groups[1].Value.Trim();
                    if (string.IsNullOrEmpty(result.CameraModel))
                    {
                        Match mModel = Regex.Match(snippet, @"modelName\s*=\s*""([^""]{1,60})""", RegexOptions.IgnoreCase);
                        if (mModel.Success)
                            result.CameraModel = mModel.Groups[1].Value.Trim();
                    }
                }
            }
        }

        private static string ExtractQuickTimeTextAtom(byte[] buf, int rangeStart, int rangeEnd, byte[] fourcc)
        {
            int search = rangeStart;
            while (search + 12 <= rangeEnd)
            {
                int idx = IndexOfBytes(buf, fourcc, search, rangeEnd);
                if (idx < 0) break;
                search = idx + 4;
                if (idx < rangeStart + 4) continue;

                uint boxSize = ReadU32(buf, idx - 4, false);
                if (boxSize < 12 || boxSize > 1024) continue;
                int boxEnd = (int)Math.Min((long)rangeEnd, (long)(idx - 4) + boxSize);
                int payloadOff = idx + 4;
                int payloadLen = boxEnd - payloadOff;
                if (payloadLen < 4) continue;

                // iTunes/MP4 ilst sub-atom: [4B dataSize]['d','a','t','a'][4B type][4B locale][UTF-8]
                if (payloadLen >= 16 &&
                    buf[payloadOff + 4] == (byte)'d' && buf[payloadOff + 5] == (byte)'a' &&
                    buf[payloadOff + 6] == (byte)'t' && buf[payloadOff + 7] == (byte)'a')
                {
                    uint dataSize = ReadU32(buf, payloadOff, false);
                    if (dataSize > 16 && payloadOff + (long)dataSize <= boxEnd)
                    {
                        string text = CleanPrintableMetadataString(Encoding.UTF8.GetString(buf, payloadOff + 16, (int)dataSize - 16));
                        if (!string.IsNullOrEmpty(text)) return text;
                    }
                }
                else
                {
                    // Classic QuickTime international text atom: [2B len][2B lang][text]
                    int strLen = (buf[payloadOff] << 8) | buf[payloadOff + 1];
                    if (strLen > 0 && payloadOff + 4 + strLen <= boxEnd)
                    {
                        string text = CleanPrintableMetadataString(Encoding.UTF8.GetString(buf, payloadOff + 4, strLen));
                        if (!string.IsNullOrEmpty(text)) return text;
                    }
                }
            }
            return "";
        }

        private static string ExtractQuickTimeMdtaKeyValue(byte[] buf, int rangeStart, int rangeEnd, string keyName)
        {
            byte[] keysSig = new byte[] { (byte)'k', (byte)'e', (byte)'y', (byte)'s' };
            int keysIdx = IndexOfBytes(buf, keysSig, rangeStart, rangeEnd);
            if (keysIdx < rangeStart + 4 || keysIdx + 12 > rangeEnd) return "";

            uint keysBoxSize = ReadU32(buf, keysIdx - 4, false);
            if (keysBoxSize < 16 || keysIdx - 4 + (long)keysBoxSize > rangeEnd) return "";
            uint entryCount = ReadU32(buf, keysIdx + 8, false);
            if (entryCount == 0 || entryCount > 256) return "";

            int pos = keysIdx + 12;
            int keysEnd = (int)((long)(keysIdx - 4) + keysBoxSize);
            int targetKeyIndex = -1;
            for (int i = 1; i <= (int)entryCount; i++)
            {
                if (pos + 8 > keysEnd) break;
                uint kSize = ReadU32(buf, pos, false);
                if (kSize < 8 || pos + (long)kSize > keysEnd) break;
                if (kSize > 8)
                {
                    string kVal = Encoding.ASCII.GetString(buf, pos + 8, (int)kSize - 8);
                    if (string.Equals(kVal, keyName, StringComparison.OrdinalIgnoreCase))
                    {
                        targetKeyIndex = i;
                        break;
                    }
                }
                pos += (int)kSize;
            }
            if (targetKeyIndex <= 0) return "";

            byte[] ilstSig = new byte[] { (byte)'i', (byte)'l', (byte)'s', (byte)'t' };
            int ilstIdx = IndexOfBytes(buf, ilstSig, keysEnd, rangeEnd);
            if (ilstIdx < keysEnd + 4 || ilstIdx + 8 > rangeEnd) return "";
            uint ilstBoxSize = ReadU32(buf, ilstIdx - 4, false);
            if (ilstBoxSize < 16 || ilstIdx - 4 + (long)ilstBoxSize > rangeEnd) return "";

            int ipos = ilstIdx + 4;
            int ilstEnd = (int)((long)(ilstIdx - 4) + ilstBoxSize);
            while (ipos + 8 <= ilstEnd)
            {
                uint itemSize = ReadU32(buf, ipos, false);
                uint itemKeyIdx = ReadU32(buf, ipos + 4, false);
                if (itemSize < 8 || ipos + (long)itemSize > ilstEnd) break;
                if ((int)itemKeyIdx == targetKeyIndex && itemSize >= 24)
                {
                    int dataOff = ipos + 8;
                    if (dataOff + 16 <= ilstEnd &&
                        buf[dataOff + 4] == (byte)'d' && buf[dataOff + 5] == (byte)'a' &&
                        buf[dataOff + 6] == (byte)'t' && buf[dataOff + 7] == (byte)'a')
                    {
                        uint dataSize = ReadU32(buf, dataOff, false);
                        if (dataSize > 16 && dataOff + (long)dataSize <= ipos + (long)itemSize)
                        {
                            return CleanPrintableMetadataString(Encoding.UTF8.GetString(buf, dataOff + 16, (int)dataSize - 16));
                        }
                    }
                }
                ipos += (int)itemSize;
            }
            return "";
        }

        private static string CleanPrintableMetadataString(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int zero = raw.IndexOf('\0');
            if (zero >= 0) raw = raw.Substring(0, zero);
            raw = raw.Trim();
            if (raw.Length == 0 || raw.Length > 64) return "";
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < 0x20 || c == 0x7F) return "";
            }
            return raw;
        }

        private static bool IsAudioOrTimecodeFourCC(string fcc)
        {
            return fcc == "mp4a" || fcc == "sowt" || fcc == "twos" || fcc == "lpcm" || fcc == "fl32"
                || fcc == "fl64" || fcc == "in24" || fcc == "in32" || fcc == "alac" || fcc == "ac-3"
                || fcc == "ec-3" || fcc == "tmcd" || fcc == "text" || fcc == "sbtl"
                || fcc == "mebx" || fcc == "mett" || fcc == "gpmd" || fcc == "rtmd" || fcc == "fdsc";
        }

        private static DateTime? ResolveMovCreationTime(ulong secsSince1904, DateTime fileLastWriteTime)
        {
            if (secsSince1904 < 3187296000UL || secsSince1904 > 7000000000UL) // roughly 2005..2125
                return null;
            try
            {
                DateTime epochUtc = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                DateTime asUtcToLocal = epochUtc.AddSeconds((double)secsSince1904).ToLocalTime();
                DateTime epochLocal = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Local);
                DateTime asRawLocal = epochLocal.AddSeconds((double)secsSince1904);

                if (fileLastWriteTime != DateTime.MinValue)
                {
                    double diffRawMin = Math.Abs((asRawLocal - fileLastWriteTime).TotalMinutes);
                    double diffUtcMin = Math.Abs((asUtcToLocal - fileLastWriteTime).TotalMinutes);
                    if (diffRawMin <= 15.0 && diffRawMin < diffUtcMin)
                        return asRawLocal;
                }
                if (asUtcToLocal.Year >= 2005 && asUtcToLocal.Year <= 2050)
                    return asUtcToLocal;
            }
            catch { }
            return null;
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle)
        {
            return IndexOfBytes(haystack, needle, 0);
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int startIndex)
        {
            if (haystack == null) return -1;
            return IndexOfBytes(haystack, needle, startIndex, haystack.Length);
        }

        private static int IndexOfBytes(byte[] haystack, byte[] needle, int startIndex, int endExclusive)
        {
            if (haystack == null || needle == null || needle.Length == 0 || startIndex < 0)
                return -1;
            int boundedEnd = endExclusive < haystack.Length ? endExclusive : haystack.Length;
            int limit = boundedEnd - needle.Length;
            for (int i = startIndex; i <= limit; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static Dictionary<ushort, TiffTagEntry> ParseTiffIfd(byte[] buf, bool littleEndian, int ifdOff, int baseOff)
        {
            Dictionary<ushort, TiffTagEntry> tags = new Dictionary<ushort, TiffTagEntry>();
            if (buf == null || ifdOff <= 0 || ifdOff + 2 > buf.Length) return tags;

            try
            {
                ushort numEntries = ReadU16(buf, ifdOff, littleEndian);
                if (numEntries > 512) return tags;
                long cumulativeCopied = 0;
                for (int i = 0; i < numEntries; i++)
                {
                    int entOff = ifdOff + 2 + i * 12;
                    if (entOff + 12 > buf.Length) break;

                    ushort tag = ReadU16(buf, entOff, littleEndian);
                    ushort ttype = ReadU16(buf, entOff + 2, littleEndian);
                    uint count = ReadU32(buf, entOff + 4, littleEndian);
                    uint valOff = ReadU32(buf, entOff + 8, littleEndian);

                    long totalBytesLong = (long)count * GetTiffTypeSize(ttype);
                    byte[] rawBytes;
                    if (totalBytesLong <= 4)
                    {
                        int take = (int)Math.Max(0, Math.Min(4, totalBytesLong));
                        rawBytes = new byte[take];
                        if (take > 0 && entOff + 8 + take <= buf.Length)
                            Buffer.BlockCopy(buf, entOff + 8, rawBytes, 0, take);
                    }
                    else
                    {
                        long realOff = (long)baseOff + valOff;
                        if (realOff >= 0 && totalBytesLong <= 64 * 1024 && cumulativeCopied + totalBytesLong <= 256 * 1024 && realOff + totalBytesLong <= buf.Length)
                        {
                            int len = (int)totalBytesLong;
                            rawBytes = new byte[len];
                            Buffer.BlockCopy(buf, (int)realOff, rawBytes, 0, len);
                            cumulativeCopied += len;
                        }
                        else
                        {
                            rawBytes = new byte[0];
                        }
                    }

                    TiffTagEntry entry = new TiffTagEntry();
                    entry.Type = ttype;
                    entry.Count = count;
                    entry.RawBytes = rawBytes;
                    entry.ValueOrOffset = valOff;
                    tags[tag] = entry;
                }
            }
            catch { }
            return tags;
        }

        private static DateTime? ParseExifDateTime(byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length < 19) return null;
            try
            {
                string s = Encoding.ASCII.GetString(rawBytes).TrimEnd('\0', ' ').Trim();
                if (s.Length >= 19)
                {
                    DateTime dt;
                    if (DateTime.TryParseExact(s.Substring(0, 19), "yyyy:MM:dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
                    {
                        if (dt.Year >= 2000) return dt;
                    }
                }
            }
            catch { }
            return null;
        }

        private static bool HasAnyNonZero(byte[] data, int startIndex, int length)
        {
            int end = Math.Min(data.Length, startIndex + length);
            for (int i = startIndex; i < end; i++)
            {
                if (data[i] != 0) return true;
            }
            return false;
        }

        private static bool ContainsAscii(byte[] haystack, string ascii)
        {
            return IndexOfBytes(haystack, Encoding.ASCII.GetBytes(ascii)) != -1;
        }

        private static bool StartsWithAscii(byte[] buf, string ascii)
        {
            if (buf == null || buf.Length < ascii.Length) return false;
            for (int i = 0; i < ascii.Length; i++)
            {
                if (buf[i] != (byte)ascii[i]) return false;
            }
            return true;
        }

        public static NefInspectionResult InspectNefShootingMode(string filePath)
        {
            NefInspectionResult res = new NefInspectionResult();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return res;

            string extLower = Path.GetExtension(filePath).ToLowerInvariant();
            if (extLower == ".nefx")
                res.IsPixelShift = true;

            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] sample = ReadHead(fs, 512 * 1024);
                    if (sample.Length < 8) return res;

                    bool littleEndian;
                    if (sample[0] == (byte)'I' && sample[1] == (byte)'I') littleEndian = true;
                    else if (sample[0] == (byte)'M' && sample[1] == (byte)'M') littleEndian = false;
                    else return res;

                    ushort magic = ReadU16(sample, 2, littleEndian);
                    if (magic != 42) return res;

                    uint ifd0Off = ReadU32(sample, 4, littleEndian);
                    if (ifd0Off + 4096L > sample.Length)
                    {
                        fs.Position = 0;
                        sample = ReadHead(fs, 2 * 1024 * 1024);
                    }

                    Dictionary<ushort, TiffTagEntry> ifd0 = ifd0Off <= int.MaxValue
                        ? ParseTiffIfd(sample, littleEndian, (int)ifd0Off, 0)
                        : new Dictionary<ushort, TiffTagEntry>();

                    TiffTagEntry t0132;
                    if (ifd0.TryGetValue(0x0132, out t0132))
                    {
                        DateTime? dt0 = ParseExifDateTime(t0132.RawBytes);
                        if (dt0.HasValue) res.ShootDateTime = dt0;
                    }

                    Dictionary<ushort, TiffTagEntry> exifIfd = new Dictionary<ushort, TiffTagEntry>();
                    TiffTagEntry tExif;
                    if (ifd0.TryGetValue(0x8769, out tExif))
                    {
                        long exifOff = tExif.ValueOrOffset;
                        if (exifOff + 16384L > sample.Length)
                        {
                            int targetLen = (int)Math.Max(sample.Length, Math.Min(exifOff + 256 * 1024, 4 * 1024 * 1024));
                            fs.Position = 0;
                            sample = ReadHead(fs, targetLen);
                        }
                        if (exifOff <= int.MaxValue)
                            exifIfd = ParseTiffIfd(sample, littleEndian, (int)exifOff, 0);
                    }

                    TiffTagEntry t9003;
                    if (exifIfd.TryGetValue(0x9003, out t9003))
                    {
                        DateTime? dtOrig = ParseExifDateTime(t9003.RawBytes);
                        if (dtOrig.HasValue) res.ShootDateTime = dtOrig;
                    }
                    ApplyExifSubSecFromIfd(exifIfd, res);

                    if (!res.ShootDateTime.HasValue)
                    {
                        string asciiChunk = Encoding.GetEncoding("latin1").GetString(sample);
                        Match m = ExifDateTimeRegex.Match(asciiChunk);
                        if (m.Success)
                        {
                            DateTime dtFb;
                            if (DateTime.TryParseExact(m.Value, "yyyy:MM:dd HH:mm:ss",
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out dtFb) && dtFb.Year >= 2010)
                            {
                                res.ShootDateTime = dtFb;
                            }
                        }
                    }

                    PopulateMetadataFromIfds(sample, littleEndian, ifd0, exifIfd, res, !ifd0.ContainsKey(0x014A));
                    if (res.StarRating == 0)
                    {
                        int xmpRating = ParseXmpRatingFromBuffer(sample, 0, Math.Min(sample.Length, 256 * 1024));
                        if (xmpRating > 0) res.StarRating = xmpRating;
                    }

                    // Extract full-resolution dimensions from TIFF/EP SubIFDs (0x014A) — standard on Nikon NEF
                    int subRawW, subRawH, subCropW, subCropH, subOtherW, subOtherH;
                    ExtractSubIfdDimensions(fs, ref sample, littleEndian, ifd0,
                        out subRawW, out subRawH, out subCropW, out subCropH, out subOtherW, out subOtherH);

                    // Ensure MakerNote offset (0x927C) falls inside the read buffer before parsing
                    TiffTagEntry t927CPre;
                    if (exifIfd.TryGetValue(0x927C, out t927CPre) && t927CPre.ValueOrOffset <= int.MaxValue)
                    {
                        long mnNeed = (long)t927CPre.ValueOrOffset + 32768L;
                        if (mnNeed > sample.Length && t927CPre.ValueOrOffset < 4 * 1024 * 1024)
                        {
                            int targetLen = (int)Math.Max(sample.Length, Math.Min(mnNeed + 65536L, 4 * 1024 * 1024));
                            fs.Position = 0;
                            sample = ReadHead(fs, targetLen);
                        }
                    }

                    int mnCropW, mnCropH, mnHiSpeedCropW, mnHiSpeedCropH, mnHiSpeedFullW, mnHiSpeedFullH;
                    ParseNikonMakerNote(sample, littleEndian, exifIfd, 0, res, true,
                        out mnCropW, out mnCropH, out mnHiSpeedCropW, out mnHiSpeedCropH, out mnHiSpeedFullW, out mnHiSpeedFullH);

                    ApplyPreferredNefDimensions(res, mnCropW, mnCropH, subCropW, subCropH,
                        subRawW, subRawH, mnHiSpeedCropW, mnHiSpeedCropH, mnHiSpeedFullW, mnHiSpeedFullH, subOtherW, subOtherH);

                    if (string.IsNullOrEmpty(res.ImageAreaLabel))
                    {
                        res.ImageAreaLabel = ResolveImageAreaFallback(
                            res.CameraMake, res.CameraModel, res.FocalLengthMm, res.FocalLength35mm, res.PixelWidth, res.PixelHeight);
                    }

                    if (!res.IsPixelShift &&
                        (ContainsAscii(sample, "PixelShift") || ContainsAscii(sample, "Pixel Shift") || ContainsAscii(sample, "NRW_PixelShift")))
                    {
                        res.IsPixelShift = true;
                    }
                    if (!res.IsFocusShift &&
                        (ContainsAscii(sample, "FocusShift") || ContainsAscii(sample, "Focus Shift")))
                    {
                        res.IsFocusShift = true;
                    }
                }
            }
            catch { }

            return res;
        }

        /// <summary>
        /// Parses EXIF shooting metadata and star rating (TIFF 0x4746 / 0x4749 / XMP) from .JPG or .HIF files.
        /// </summary>
        public static NefInspectionResult InspectJpgOrHifMetadata(string filePath)
        {
            NefInspectionResult res = new NefInspectionResult();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return res;

            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] sample = ReadHead(fs, 256 * 1024);
                    if (sample.Length < 12) return res;

                    int tiffBase = -1;
                    if (sample[0] == 0xFF && sample[1] == 0xD8)
                    {
                        // Walk JPEG marker segments to locate Exif APP1 and Adobe XMP APP1
                        int pos = 2;
                        while (pos + 4 <= sample.Length)
                        {
                            if (sample[pos] != 0xFF)
                            {
                                pos++;
                                continue;
                            }
                            while (pos < sample.Length && sample[pos] == 0xFF) pos++;
                            if (pos >= sample.Length) break;

                            byte marker = sample[pos++];
                            if (marker == 0xD9 || marker == 0xDA) break; // EOI or SOS
                            if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
                                continue;

                            if (pos + 2 > sample.Length) break;
                            int segLen = (sample[pos] << 8) | sample[pos + 1];
                            if (segLen < 2 || pos + segLen > sample.Length) break;
                            int dataOff = pos + 2;
                            int dataLen = segLen - 2;

                            if (marker == 0xE1)
                            {
                                if (tiffBase < 0 && dataLen >= 14 &&
                                    sample[dataOff] == (byte)'E' && sample[dataOff + 1] == (byte)'x' &&
                                    sample[dataOff + 2] == (byte)'i' && sample[dataOff + 3] == (byte)'f' &&
                                    sample[dataOff + 4] == 0 && sample[dataOff + 5] == 0)
                                {
                                    tiffBase = dataOff + 6;
                                }
                                else if (res.StarRating == 0 && dataLen > 29 &&
                                    MatchesAsciiAt(sample, dataOff, "http://ns.adobe.com/xap/1.0/"))
                                {
                                    int r = ParseXmpRatingFromBuffer(sample, dataOff + 29, dataLen - 29);
                                    if (r > 0) res.StarRating = r;
                                }
                            }
                            else if ((marker == 0xC0 || marker == 0xC1 || marker == 0xC2) && dataLen >= 5 && res.PixelWidth == 0)
                            {
                                int jh = (sample[dataOff + 1] << 8) | sample[dataOff + 2];
                                int jw = (sample[dataOff + 3] << 8) | sample[dataOff + 4];
                                if (jw >= 16 && jw <= 32768 && jh >= 16 && jh <= 32768)
                                {
                                    res.PixelWidth = jw;
                                    res.PixelHeight = jh;
                                }
                            }
                            pos += segLen;
                        }
                    }
                    else
                    {
                        // HEIF / HIF (ISO BMFF): locate embedded "Exif\0\0II" or "Exif\0\0MM", plus ispe dimensions & irot rotation
                        int iiIdx = IndexOfBytes(sample, new byte[] { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'I', (byte)'I' });
                        int mmIdx = IndexOfBytes(sample, new byte[] { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0, (byte)'M', (byte)'M' });
                        int found = -1;
                        if (iiIdx >= 0 && mmIdx >= 0) found = Math.Min(iiIdx, mmIdx);
                        else if (iiIdx >= 0) found = iiIdx;
                        else if (mmIdx >= 0) found = mmIdx;
                        if (found >= 0) tiffBase = found + 6;

                        ExtractHeifIspeAndIrot(sample, res);
                    }

                    if (tiffBase >= 0 && tiffBase + 8 <= sample.Length)
                    {
                        bool littleEndian = sample[tiffBase] == (byte)'I' && sample[tiffBase + 1] == (byte)'I';
                        bool bigEndian = sample[tiffBase] == (byte)'M' && sample[tiffBase + 1] == (byte)'M';
                        if (littleEndian || bigEndian)
                        {
                            ushort magic = ReadU16(sample, tiffBase + 2, littleEndian);
                            if (magic == 42)
                            {
                                uint ifd0Rel = ReadU32(sample, tiffBase + 4, littleEndian);
                                Dictionary<ushort, TiffTagEntry> ifd0 = (ifd0Rel <= int.MaxValue && tiffBase + (long)ifd0Rel < sample.Length)
                                    ? ParseTiffIfd(sample, littleEndian, tiffBase + (int)ifd0Rel, tiffBase)
                                    : new Dictionary<ushort, TiffTagEntry>();

                                TiffTagEntry t0132;
                                if (ifd0.TryGetValue(0x0132, out t0132))
                                {
                                    DateTime? dt0 = ParseExifDateTime(t0132.RawBytes);
                                    if (dt0.HasValue) res.ShootDateTime = dt0;
                                }

                                Dictionary<ushort, TiffTagEntry> exifIfd = new Dictionary<ushort, TiffTagEntry>();
                                TiffTagEntry tExif;
                                if (ifd0.TryGetValue(0x8769, out tExif) && tExif.ValueOrOffset <= int.MaxValue)
                                {
                                    long exifAbs = (long)tiffBase + tExif.ValueOrOffset;
                                    if (exifAbs >= 0 && exifAbs < sample.Length)
                                        exifIfd = ParseTiffIfd(sample, littleEndian, (int)exifAbs, tiffBase);
                                }

                                TiffTagEntry t9003;
                                if (exifIfd.TryGetValue(0x9003, out t9003))
                                {
                                    DateTime? dtOrig = ParseExifDateTime(t9003.RawBytes);
                                    if (dtOrig.HasValue) res.ShootDateTime = dtOrig;
                                }
                                ApplyExifSubSecFromIfd(exifIfd, res);

                                PopulateMetadataFromIfds(sample, littleEndian, ifd0, exifIfd, res, true);

                                int jMnCropW, jMnCropH, jMnHsCropW, jMnHsCropH, jMnHsFullW, jMnHsFullH;
                                ParseNikonMakerNote(sample, littleEndian, exifIfd, tiffBase, res, false,
                                    out jMnCropW, out jMnCropH, out jMnHsCropW, out jMnHsCropH, out jMnHsFullW, out jMnHsFullH);

                                if (string.IsNullOrEmpty(res.ImageAreaLabel))
                                {
                                    res.ImageAreaLabel = ResolveImageAreaFallback(
                                        res.CameraMake, res.CameraModel, res.FocalLengthMm, res.FocalLength35mm, res.PixelWidth, res.PixelHeight);
                                }
                            }
                        }
                    }

                    if (res.StarRating == 0)
                    {
                        int xmpRating = ParseXmpRatingFromBuffer(sample, 0, sample.Length);
                        if (xmpRating > 0) res.StarRating = xmpRating;
                    }
                }
            }
            catch { }

            return res;
        }

        private static bool MatchesAsciiAt(byte[] buf, int offset, string ascii)
        {
            if (buf == null || offset < 0 || offset + ascii.Length > buf.Length) return false;
            for (int i = 0; i < ascii.Length; i++)
            {
                if (buf[offset + i] != (byte)ascii[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// Quickly reads TIFF IFD0 Make (0x010F) and Model (0x0110) from TIFF-based RAWs (e.g. .DNG).
        /// </summary>
        public static void TryReadTiffMakeModel(string filePath, out string make, out string model)
        {
            make = "";
            model = "";
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    byte[] sample = ReadHead(fs, 64 * 1024);
                    if (sample.Length < 12) return;
                    bool littleEndian;
                    if (sample[0] == (byte)'I' && sample[1] == (byte)'I') littleEndian = true;
                    else if (sample[0] == (byte)'M' && sample[1] == (byte)'M') littleEndian = false;
                    else return;
                    if (ReadU16(sample, 2, littleEndian) != 42) return;
                    uint ifd0Off = ReadU32(sample, 4, littleEndian);
                    if (ifd0Off > int.MaxValue || ifd0Off + 2 >= sample.Length) return;
                    Dictionary<ushort, TiffTagEntry> ifd0 = ParseTiffIfd(sample, littleEndian, (int)ifd0Off, 0);
                    TiffTagEntry tMake;
                    if (ifd0.TryGetValue(0x010F, out tMake))
                        make = ParseCleanAscii(tMake.RawBytes);
                    TiffTagEntry tModel;
                    if (ifd0.TryGetValue(0x0110, out tModel))
                        model = ParseCleanAscii(tModel.RawBytes);
                }
            }
            catch { }
        }

        private static void ExtractHeifIspeAndIrot(byte[] sample, NefInspectionResult res)
        {
            if (sample == null || sample.Length < 24 || res == null) return;
            // Pick largest ispe box (main image vs embedded thumbnail)
            byte[] ispeSig = new byte[] { (byte)'i', (byte)'s', (byte)'p', (byte)'e' };
            int search = 0;
            long bestArea = 0;
            while (search + 16 <= sample.Length)
            {
                int idx = IndexOfBytes(sample, ispeSig, search);
                if (idx < 0) break;
                search = idx + 4;
                if (idx < 4 || idx + 16 > sample.Length) continue;
                uint sz = ReadU32(sample, idx - 4, false);
                if (sz < 20 || sz > 64) continue;
                int w = (int)ReadU32(sample, idx + 8, false);
                int h = (int)ReadU32(sample, idx + 12, false);
                if (w >= 64 && w <= 32768 && h >= 64 && h <= 32768)
                {
                    long area = (long)w * h;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        res.PixelWidth = w;
                        res.PixelHeight = h;
                    }
                }
            }

            // Optional HEIF irot box (angle * 90 deg CCW -> convert to EXIF orientation if EXIF didn't set one)
            byte[] irotSig = new byte[] { (byte)'i', (byte)'r', (byte)'o', (byte)'t' };
            int irotIdx = IndexOfBytes(sample, irotSig, 0);
            if (irotIdx >= 4 && irotIdx + 5 <= sample.Length)
            {
                uint sz = ReadU32(sample, irotIdx - 4, false);
                if (sz == 9)
                {
                    int angleCode = sample[irotIdx + 4] & 0x03;
                    if (angleCode == 1) res.ExifOrientation = 8;      // 90 CCW = 270 CW
                    else if (angleCode == 2) res.ExifOrientation = 3; // 180
                    else if (angleCode == 3) res.ExifOrientation = 6; // 270 CCW = 90 CW
                }
            }
        }

        public static bool TryParseExifSubSecTicks(byte[] rawBytes, out long ticks)
        {
            ticks = 0;
            if (rawBytes == null || rawBytes.Length == 0) return false;
            string s = Encoding.ASCII.GetString(rawBytes).Trim('\0', ' ', '\t', '\r', '\n');
            if (s.Length == 0) return false;

            int digits = 0;
            long val = 0;
            for (int i = 0; i < s.Length && digits < 7; i++)
            {
                char c = s[i];
                if (c >= '0' && c <= '9')
                {
                    val = val * 10L + (c - '0');
                    digits++;
                }
                else
                {
                    break;
                }
            }
            if (digits == 0) return false;
            while (digits < 7)
            {
                val *= 10L;
                digits++;
            }
            ticks = val;
            return true;
        }

        private static void ApplyExifSubSecFromIfd(Dictionary<ushort, TiffTagEntry> exifIfd, NefInspectionResult res)
        {
            if (exifIfd == null || res == null || !res.ShootDateTime.HasValue) return;
            ushort[] subSecTags = new ushort[] { 0x9291, 0x9290, 0x9292 };
            for (int i = 0; i < subSecTags.Length; i++)
            {
                TiffTagEntry entry;
                if (exifIfd.TryGetValue(subSecTags[i], out entry))
                {
                    long subTicks;
                    if (TryParseExifSubSecTicks(entry.RawBytes, out subTicks))
                    {
                        DateTime baseDt = res.ShootDateTime.Value;
                        // Strip any existing sub-second ticks before applying EXIF sub-second precision
                        long secAlignedTicks = baseDt.Ticks - (baseDt.Ticks % TimeSpan.TicksPerSecond);
                        res.ShootDateTime = new DateTime(secAlignedTicks + subTicks, baseDt.Kind);
                        res.HasSubSecTime = true;
                        return;
                    }
                }
            }
        }

        private static int ReadTiffIntTag(Dictionary<ushort, TiffTagEntry> ifd, ushort tagId, bool littleEndian)
        {
            TiffTagEntry entry;
            if (ifd == null || !ifd.TryGetValue(tagId, out entry) || entry.RawBytes == null) return 0;
            if (entry.Type == 3 && entry.RawBytes.Length >= 2)
                return ReadU16(entry.RawBytes, 0, littleEndian);
            if (entry.Type == 4 && entry.RawBytes.Length >= 4)
                return (int)ReadU32(entry.RawBytes, 0, littleEndian);
            if (entry.RawBytes.Length >= 4)
                return (int)ReadU32(entry.RawBytes, 0, littleEndian);
            if (entry.RawBytes.Length >= 2)
                return ReadU16(entry.RawBytes, 0, littleEndian);
            return 0;
        }

        private static bool TryReadTiffTwoInts(
            Dictionary<ushort, TiffTagEntry> ifd,
            ushort tagId,
            bool littleEndian,
            out int v1,
            out int v2)
        {
            v1 = 0;
            v2 = 0;
            TiffTagEntry entry;
            if (ifd == null || !ifd.TryGetValue(tagId, out entry) || entry.RawBytes == null || entry.Count < 2)
                return false;
            if (entry.Type == 3 && entry.RawBytes.Length >= 4)
            {
                v1 = ReadU16(entry.RawBytes, 0, littleEndian);
                v2 = ReadU16(entry.RawBytes, 2, littleEndian);
                return v1 > 0 && v2 > 0;
            }
            if (entry.Type == 4 && entry.RawBytes.Length >= 8)
            {
                v1 = (int)ReadU32(entry.RawBytes, 0, littleEndian);
                v2 = (int)ReadU32(entry.RawBytes, 4, littleEndian);
                return v1 > 0 && v2 > 0;
            }
            if (entry.Type == 5 && entry.RawBytes.Length >= 16)
            {
                uint n1 = ReadU32(entry.RawBytes, 0, littleEndian);
                uint d1 = ReadU32(entry.RawBytes, 4, littleEndian);
                uint n2 = ReadU32(entry.RawBytes, 8, littleEndian);
                uint d2 = ReadU32(entry.RawBytes, 12, littleEndian);
                if (d1 > 0 && d2 > 0)
                {
                    v1 = (int)Math.Round((double)n1 / d1);
                    v2 = (int)Math.Round((double)n2 / d2);
                    return v1 > 0 && v2 > 0;
                }
            }
            return false;
        }

        private static void ExtractSubIfdDimensions(
            FileStream fs,
            ref byte[] sample,
            bool littleEndian,
            Dictionary<ushort, TiffTagEntry> ifd0,
            out int rawW,
            out int rawH,
            out int cropW,
            out int cropH,
            out int maxOtherW,
            out int maxOtherH)
        {
            rawW = 0; rawH = 0;
            cropW = 0; cropH = 0;
            maxOtherW = 0; maxOtherH = 0;
            if (ifd0 == null || sample == null) return;

            TiffTagEntry tSub;
            if (!ifd0.TryGetValue(0x014A, out tSub) || tSub.Count == 0) return;

            List<uint> offsets = new List<uint>();
            if (tSub.Count == 1)
            {
                if (tSub.ValueOrOffset > 0) offsets.Add(tSub.ValueOrOffset);
            }
            else if (tSub.RawBytes != null && tSub.RawBytes.Length >= 4)
            {
                int maxCnt = (int)Math.Min(8u, Math.Min(tSub.Count, (uint)(tSub.RawBytes.Length / 4)));
                for (int i = 0; i < maxCnt; i++)
                {
                    uint off = ReadU32(tSub.RawBytes, i * 4, littleEndian);
                    if (off > 0) offsets.Add(off);
                }
            }
            if (offsets.Count == 0) return;

            long maxNeeded = 0;
            for (int i = 0; i < offsets.Count; i++)
            {
                if (offsets[i] < 4u * 1024u * 1024u)
                {
                    long need = (long)offsets[i] + 16384L;
                    if (need > maxNeeded) maxNeeded = need;
                }
            }
            if (fs != null && maxNeeded > sample.Length)
            {
                int targetLen = (int)Math.Max(sample.Length, Math.Min(maxNeeded + 65536L, 4 * 1024 * 1024));
                fs.Position = 0;
                sample = ReadHead(fs, targetLen);
            }

            long bestRawArea = 0;
            long bestCropArea = 0;
            long bestOtherArea = 0;
            for (int i = 0; i < offsets.Count; i++)
            {
                long off = offsets[i];
                if (off <= 0 || off + 2 >= sample.Length || off > int.MaxValue) continue;
                Dictionary<ushort, TiffTagEntry> sub = ParseTiffIfd(sample, littleEndian, (int)off, 0);
                if (sub.Count == 0) continue;

                int subType = ReadTiffIntTag(sub, 0x00FE, littleEndian);
                int w = ReadTiffIntTag(sub, 0x0100, littleEndian);
                int h = ReadTiffIntTag(sub, 0x0101, littleEndian);

                if (subType == 0)
                {
                    int cw, ch;
                    if (TryReadTiffTwoInts(sub, 0xC620, littleEndian, out cw, out ch)
                        && cw >= 320 && cw <= 32768 && ch >= 240 && ch <= 32768)
                    {
                        long cArea = (long)cw * ch;
                        if (cArea > bestCropArea)
                        {
                            bestCropArea = cArea;
                            cropW = cw;
                            cropH = ch;
                        }
                    }
                    if (w >= 64 && w <= 32768 && h >= 64 && h <= 32768)
                    {
                        long area = (long)w * h;
                        if (area > bestRawArea)
                        {
                            bestRawArea = area;
                            rawW = w;
                            rawH = h;
                        }
                    }
                }
                else if (w >= 320 && w <= 32768 && h >= 240 && h <= 32768)
                {
                    long area = (long)w * h;
                    if (area > bestOtherArea)
                    {
                        bestOtherArea = area;
                        maxOtherW = w;
                        maxOtherH = h;
                    }
                }
            }
        }

        private static void ApplyPreferredNefDimensions(
            NefInspectionResult res,
            int mnCropW, int mnCropH,
            int subCropW, int subCropH,
            int subRawW, int subRawH,
            int mnHsCropW, int mnHsCropH,
            int mnHsFullW, int mnHsFullH,
            int subOtherW, int subOtherH)
        {
            if (res == null) return;
            bool hsIsActiveCrop = mnHsCropW >= 320 && mnHsCropH >= 240
                && mnHsFullW > 0 && mnHsFullH > 0
                && (mnHsCropW < mnHsFullW || mnHsCropH < mnHsFullH);

            if (mnCropW >= 320 && mnCropH >= 240)
            {
                res.PixelWidth = mnCropW;
                res.PixelHeight = mnCropH;
            }
            else if (subCropW >= 320 && subCropH >= 240)
            {
                res.PixelWidth = subCropW;
                res.PixelHeight = subCropH;
            }
            else if (hsIsActiveCrop)
            {
                res.PixelWidth = mnHsCropW;
                res.PixelHeight = mnHsCropH;
            }
            else if (subRawW >= 320 && subRawH >= 240)
            {
                res.PixelWidth = subRawW;
                res.PixelHeight = subRawH;
            }
            else if (mnHsCropW >= 320 && mnHsCropH >= 240)
            {
                res.PixelWidth = mnHsCropW;
                res.PixelHeight = mnHsCropH;
            }
            else if (mnHsFullW >= 320 && mnHsFullH >= 240)
            {
                res.PixelWidth = mnHsFullW;
                res.PixelHeight = mnHsFullH;
            }
            else if (subOtherW >= 320 && subOtherH >= 240)
            {
                res.PixelWidth = subOtherW;
                res.PixelHeight = subOtherH;
            }
        }

        private static void ParseNikonMakerNote(
            byte[] sample,
            bool outerLittleEndian,
            Dictionary<ushort, TiffTagEntry> exifIfd,
            int outerTiffBase,
            NefInspectionResult res,
            bool parseShootingModes,
            out int mnCropW,
            out int mnCropH,
            out int mnHiSpeedCropW,
            out int mnHiSpeedCropH,
            out int mnHiSpeedFullW,
            out int mnHiSpeedFullH)
        {
            mnCropW = 0; mnCropH = 0;
            mnHiSpeedCropW = 0; mnHiSpeedCropH = 0;
            mnHiSpeedFullW = 0; mnHiSpeedFullH = 0;
            if (sample == null || res == null) return;

            int mnOff = -1;
            TiffTagEntry t927C;
            if (exifIfd != null && exifIfd.TryGetValue(0x927C, out t927C) && t927C.ValueOrOffset <= int.MaxValue)
            {
                long candLong = (long)outerTiffBase + t927C.ValueOrOffset;
                if (candLong >= 0 && candLong + 18 <= sample.Length)
                {
                    int cand = (int)candLong;
                    if (sample[cand] == (byte)'N' && sample[cand + 1] == (byte)'i' &&
                        sample[cand + 2] == (byte)'k' && sample[cand + 3] == (byte)'o' &&
                        sample[cand + 4] == (byte)'n' && sample[cand + 5] == 0)
                    {
                        mnOff = cand;
                    }
                }
            }

            if (mnOff < 0)
            {
                bool isNikonHint = parseShootingModes
                    || (!string.IsNullOrEmpty(res.CameraMake) && res.CameraMake.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0)
                    || (!string.IsNullOrEmpty(res.CameraModel) && res.CameraModel.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0);
                if (isNikonHint)
                {
                    int searchStart = outerTiffBase >= 0 && outerTiffBase < sample.Length ? outerTiffBase : 0;
                    mnOff = IndexOfBytes(sample, new byte[] { (byte)'N', (byte)'i', (byte)'k', (byte)'o', (byte)'n', 0, 2 }, searchStart);
                }
            }

            if (mnOff < 0 || mnOff + 18 > sample.Length) return;

            int tiffBase = mnOff + 10;
            bool mnLE = outerLittleEndian;
            if (sample[tiffBase] == (byte)'I' && sample[tiffBase + 1] == (byte)'I') mnLE = true;
            else if (sample[tiffBase] == (byte)'M' && sample[tiffBase + 1] == (byte)'M') mnLE = false;

            ushort mnMagic = ReadU16(sample, tiffBase + 2, mnLE);
            if (mnMagic != 42) return;

            uint mnIfdRel = ReadU32(sample, tiffBase + 4, mnLE);
            if (mnIfdRel > int.MaxValue || tiffBase + (long)mnIfdRel >= sample.Length) return;

            Dictionary<ushort, TiffTagEntry> mnTags = ParseTiffIfd(sample, mnLE, tiffBase + (int)mnIfdRel, tiffBase);
            if (mnTags.Count == 0) return;

            // Nikon MakerNote 0x0045 CropArea: int16u[4] = left, top, width, height
            TiffTagEntry tag45;
            if (mnTags.TryGetValue(0x0045, out tag45) && tag45.RawBytes != null && tag45.RawBytes.Length >= 8)
            {
                int cw = ReadU16(tag45.RawBytes, 4, mnLE);
                int ch = ReadU16(tag45.RawBytes, 6, mnLE);
                if (cw >= 320 && cw <= 32768 && ch >= 240 && ch <= 32768)
                {
                    mnCropW = cw;
                    mnCropH = ch;
                }
            }

            // Nikon MakerNote 0x001B CropHiSpeed: int16u[7] = mode, fullW, fullH, cropW, cropH, x, y
            TiffTagEntry tag1B;
            if (mnTags.TryGetValue(0x001B, out tag1B) && tag1B.RawBytes != null && tag1B.RawBytes.Length >= 2)
            {
                ushort cropMode = ReadU16(tag1B.RawBytes, 0, mnLE);
                int fullW = tag1B.RawBytes.Length >= 6 ? ReadU16(tag1B.RawBytes, 2, mnLE) : 0;
                int fullH = tag1B.RawBytes.Length >= 6 ? ReadU16(tag1B.RawBytes, 4, mnLE) : 0;
                int cropW = tag1B.RawBytes.Length >= 10 ? ReadU16(tag1B.RawBytes, 6, mnLE) : 0;
                int cropH = tag1B.RawBytes.Length >= 10 ? ReadU16(tag1B.RawBytes, 8, mnLE) : 0;
                if (fullW >= 320 && fullW <= 32768 && fullH >= 240 && fullH <= 32768)
                {
                    mnHiSpeedFullW = fullW;
                    mnHiSpeedFullH = fullH;
                }
                if (cropW >= 320 && cropW <= 32768 && cropH >= 240 && cropH <= 32768)
                {
                    mnHiSpeedCropW = cropW;
                    mnHiSpeedCropH = cropH;
                }
                string area = DecodeNikonCropHiSpeedImageArea(
                    cropMode, fullW, fullH, cropW, cropH, res.FocalLengthMm, res.FocalLength35mm);
                if (!string.IsNullOrEmpty(area))
                    res.ImageAreaLabel = area;
            }

            if (!parseShootingModes) return;

            TiffTagEntry tag07;
            if (mnTags.TryGetValue(0x0007, out tag07))
            {
                string fm = Encoding.ASCII.GetString(tag07.RawBytes).TrimEnd('\0', ' ').Trim().ToUpperInvariant();
                res.FocusMode = fm;
                if (fm == "FSHIFT" || fm.Contains("FSHIFT"))
                    res.IsFocusShift = true;
            }

            bool hasVal89 = false;
            ushort val89 = 0;
            TiffTagEntry tag89;
            if (mnTags.TryGetValue(0x0089, out tag89) && tag89.RawBytes.Length >= 2)
            {
                hasVal89 = true;
                val89 = ReadU16(tag89.RawBytes, 0, mnLE);
                res.ShootingMode = val89;
                if ((val89 & 0x0007) == 0x04)
                    res.IsFocusShift = true;
            }

            if (mnTags.ContainsKey(0x0E2D) || mnTags.ContainsKey(0x0E2E))
                res.IsPixelShift = true;

            TiffTagEntry tag5E;
            if (mnTags.TryGetValue(0x005E, out tag5E) &&
                tag5E.RawBytes.Length >= 8 &&
                StartsWithAscii(tag5E.RawBytes, "0100") &&
                HasAnyNonZero(tag5E.RawBytes, 4, tag5E.RawBytes.Length - 4))
            {
                res.IsPixelShift = true;
                res.PixelShiftTotal = tag5E.RawBytes[4];
            }

            TiffTagEntry tag51;
            if (mnTags.TryGetValue(0x0051, out tag51) &&
                tag51.RawBytes.Length >= 12 &&
                StartsWithAscii(tag51.RawBytes, "01"))
            {
                ushort nefRawCode = ReadU16(tag51.RawBytes, 10, mnLE);
                if (nefRawCode == 10)
                    res.IsPixelShift = true;
            }

            TiffTagEntry tag56;
            if (mnTags.TryGetValue(0x0056, out tag56) &&
                tag56.RawBytes.Length >= 16 &&
                StartsWithAscii(tag56.RawBytes, "0100"))
            {
                if (HasAnyNonZero(tag56.RawBytes, 4, 4))
                {
                    StringBuilder hex = new StringBuilder(8);
                    for (int k = 4; k < 8; k++)
                        hex.Append(tag56.RawBytes[k].ToString("x2"));
                    res.SeqGroupKey = hex.ToString();
                    if (HasAnyNonZero(tag56.RawBytes, 8, 8) &&
                        hasVal89 && (val89 & 0x0007) == 0 && !res.IsFocusShift)
                    {
                        res.IsPixelShift = true;
                    }
                }
            }
        }

        public static string DecodeNikonCropHiSpeedImageArea(
            ushort cropMode,
            int fullW,
            int fullH,
            int cropW,
            int cropH,
            double focalLengthMm,
            int focalLength35mm)
        {
            switch (cropMode)
            {
                case 11: // FX Uncropped
                case 17: // FX 1:1 Crop
                case 3:  // 5:4 Crop (FX 30x24)
                    return "FX";
                case 2:  // DX Crop
                case 9:  // DX Movie 16:9 Crop
                case 12: // DX Uncropped
                case 18: // DX 1:1 Crop
                    return "DX";
                case 1:  // 1.3x Crop
                case 10: // 1.3x Movie Crop
                    return "1.3×";
                case 8:  // 2.7x Crop (Nikon 1 CX)
                    return "CX";
                case 6:  // 16:9 Crop (FX 36x20 or DX 24x13.5)
                    if (fullW > 0 && cropW > 0)
                    {
                        double wr = (double)fullW / cropW;
                        if (wr >= 1.38) return "DX";
                        if (wr <= 1.12) return "FX";
                    }
                    if (focalLengthMm >= 4.0 && focalLength35mm >= 4)
                        return (focalLength35mm / focalLengthMm) >= 1.38 ? "DX" : "FX";
                    return "FX";
                case 4:  // 3:2 Crop / 1.2x Crop
                    if (fullW > 0 && cropW > 0)
                    {
                        double wr = (double)fullW / cropW;
                        if (wr >= 1.38) return "DX";
                        if (wr >= 1.14) return "1.2×";
                    }
                    return "FX";
                case 0:  // Off — distinguish FX vs DX body via crop ratio or 35mm-eq fallback
                    if (fullW > 0 && cropW > 0)
                    {
                        double wr = (double)fullW / cropW;
                        if (wr >= 1.38 && wr <= 1.65) return "DX";
                        if (wr >= 1.14 && wr < 1.38) return "1.2×";
                    }
                    return "";
                default:
                    if (fullW > 0 && cropW > 0)
                    {
                        double wr = (double)fullW / cropW;
                        if (wr >= 1.38 && wr <= 1.65) return "DX";
                    }
                    return "";
            }
        }

        public static string ResolveImageAreaFallback(
            string cameraMake,
            string cameraModel,
            double focalLengthMm,
            int focalLength35mm,
            int pixelWidth,
            int pixelHeight)
        {
            bool isNikon = (!string.IsNullOrEmpty(cameraMake) && cameraMake.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0)
                || (!string.IsNullOrEmpty(cameraModel) && cameraModel.IndexOf("NIKON", StringComparison.OrdinalIgnoreCase) >= 0);

            if (focalLengthMm >= 4.0 && focalLength35mm >= 4)
            {
                double cf = focalLength35mm / focalLengthMm;
                if (cf >= 0.90 && cf <= 1.12)
                    return isNikon ? "FX" : "全画幅";
                if (cf >= 1.40 && cf <= 1.66)
                    return isNikon ? "DX" : "APS-C";
                if (cf >= 1.15 && cf <= 1.32)
                {
                    if (isNikon && pixelWidth > 0 && pixelHeight > 0 && Math.Abs((double)pixelWidth / pixelHeight - 1.0) <= 0.03)
                        return "FX";
                    return isNikon ? "1.2×" : "APS-H";
                }
                if (cf >= 1.88 && cf <= 2.15)
                    return "M4/3";
                if (cf >= 0.68 && cf <= 0.86)
                    return "中画幅";
            }
            return "";
        }

        private static void PopulateMetadataFromIfds(
            byte[] sample,
            bool littleEndian,
            Dictionary<ushort, TiffTagEntry> ifd0,
            Dictionary<ushort, TiffTagEntry> exifIfd,
            NefInspectionResult res,
            bool allowSmallIfd0Dimensions)
        {
            TiffTagEntry tOrient;
            if (ifd0.TryGetValue(0x0112, out tOrient) && tOrient.RawBytes != null && tOrient.RawBytes.Length >= 2)
            {
                int ori = ReadU16(tOrient.RawBytes, 0, littleEndian);
                if (ori >= 1 && ori <= 8)
                    res.ExifOrientation = ori;
            }

            // Prefer EXIF PixelXDimension/PixelYDimension (full sensor size) over IFD0 (which is often a 160x120 preview on NEF)
            int exifW = ReadTiffIntTag(exifIfd, 0xA002, littleEndian);
            int exifH = ReadTiffIntTag(exifIfd, 0xA003, littleEndian);
            if (exifW >= 64 && exifW <= 32768 && exifH >= 64 && exifH <= 32768)
            {
                if (res.PixelWidth == 0 || (long)exifW * exifH > (long)res.PixelWidth * res.PixelHeight)
                {
                    res.PixelWidth = exifW;
                    res.PixelHeight = exifH;
                }
            }
            if (res.PixelWidth == 0 || res.PixelHeight == 0)
            {
                int ifdW = ReadTiffIntTag(ifd0, 0x0100, littleEndian);
                int ifdH = ReadTiffIntTag(ifd0, 0x0101, littleEndian);
                if (ifdW >= 64 && ifdW <= 32768 && ifdH >= 64 && ifdH <= 32768
                    && (allowSmallIfd0Dimensions || Math.Max(ifdW, ifdH) >= 640))
                {
                    res.PixelWidth = ifdW;
                    res.PixelHeight = ifdH;
                }
            }

            TiffTagEntry tMake;
            if (ifd0.TryGetValue(0x010F, out tMake))
                res.CameraMake = ParseCleanAscii(tMake.RawBytes);

            TiffTagEntry tModel;
            if (ifd0.TryGetValue(0x0110, out tModel))
                res.CameraModel = ParseCleanAscii(tModel.RawBytes);

            TiffTagEntry tLens;
            if (exifIfd.TryGetValue(0xA434, out tLens))
                res.LensModel = ParseCleanAscii(tLens.RawBytes);

            TiffTagEntry tFocal;
            if (exifIfd.TryGetValue(0x920A, out tFocal))
            {
                res.FocalLengthText = FormatFocalLength(tFocal, littleEndian);
                double fVal;
                uint fNum, fDen;
                if (TryReadRational(tFocal, littleEndian, out fVal, out fNum, out fDen) && fVal > 0)
                    res.FocalLengthMm = fVal;
            }

            int focal35 = ReadTiffIntTag(exifIfd, 0xA405, littleEndian);
            if (focal35 > 0 && focal35 <= 5000)
                res.FocalLength35mm = focal35;

            TiffTagEntry tAperture;
            if (exifIfd.TryGetValue(0x829D, out tAperture))
                res.ApertureText = FormatAperture(tAperture, littleEndian);

            TiffTagEntry tShutter;
            if (exifIfd.TryGetValue(0x829A, out tShutter))
                res.ShutterSpeedText = FormatShutterSpeed(tShutter, littleEndian);

            TiffTagEntry tIso;
            if (exifIfd.TryGetValue(0x8827, out tIso) && tIso.RawBytes != null && tIso.RawBytes.Length >= 2)
            {
                ushort iso = ReadU16(tIso.RawBytes, 0, littleEndian);
                if (iso > 0)
                    res.IsoText = "ISO " + iso.ToString(CultureInfo.InvariantCulture);
            }

            TiffTagEntry tRating;
            if (ifd0.TryGetValue(0x4746, out tRating) && tRating.RawBytes != null && tRating.RawBytes.Length >= 2)
            {
                int rating = ReadU16(tRating.RawBytes, 0, littleEndian);
                if (rating >= 1 && rating <= 5) res.StarRating = rating;
            }
            if (res.StarRating == 0 && ifd0.TryGetValue(0x4749, out tRating) && tRating.RawBytes != null && tRating.RawBytes.Length >= 2)
            {
                int pct = ReadU16(tRating.RawBytes, 0, littleEndian);
                if (pct >= 90) res.StarRating = 5;
                else if (pct >= 70) res.StarRating = 4;
                else if (pct >= 45) res.StarRating = 3;
                else if (pct >= 20) res.StarRating = 2;
                else if (pct >= 1) res.StarRating = 1;
            }
            if (res.StarRating == 0)
            {
                TiffTagEntry tXmp;
                if (ifd0.TryGetValue(0x02BC, out tXmp) && tXmp.RawBytes != null && tXmp.RawBytes.Length > 0)
                {
                    int xr = ParseXmpRatingFromBuffer(tXmp.RawBytes, 0, tXmp.RawBytes.Length);
                    if (xr > 0) res.StarRating = xr;
                }
            }
        }

        private static string ParseCleanAscii(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return "";
            try
            {
                int zero = Array.IndexOf(raw, (byte)0);
                int len = zero >= 0 ? zero : raw.Length;
                if (len <= 0) return "";
                string decoded = Encoding.UTF8.GetString(raw, 0, len).Trim();
                StringBuilder sb = new StringBuilder(Math.Min(128, decoded.Length));
                for (int i = 0; i < decoded.Length && sb.Length < 128; i++)
                {
                    char c = decoded[i];
                    if (c < 0x20 || c == 0x7F)
                        continue;
                    sb.Append(c);
                }
                return sb.ToString().Trim();
            }
            catch
            {
                return "";
            }
        }

        private static bool TryReadRational(TiffTagEntry entry, bool littleEndian, out double value, out uint num, out uint den)
        {
            value = 0;
            num = 0;
            den = 0;
            if (entry.RawBytes == null || entry.RawBytes.Length < 8) return false;
            num = ReadU32(entry.RawBytes, 0, littleEndian);
            den = ReadU32(entry.RawBytes, 4, littleEndian);
            if (den == 0) return false;
            value = (double)num / den;
            return true;
        }

        private static string FormatFocalLengthFromRational(uint num, uint den)
        {
            if (den == 0 || num == 0) return "";
            double val = (double)num / den;
            if (val <= 0 || val > 5000) return "";
            if (Math.Abs(val - Math.Round(val)) < 0.05)
                return string.Format(CultureInfo.InvariantCulture, "{0:0}mm", Math.Round(val));
            return string.Format(CultureInfo.InvariantCulture, "{0:0.0}mm", val);
        }

        private static string FormatApertureFromRational(uint num, uint den)
        {
            if (den == 0 || num == 0) return "";
            double val = (double)num / den;
            if (val <= 0 || val > 128) return "";
            if (Math.Abs(val - Math.Round(val)) < 0.05)
                return string.Format(CultureInfo.InvariantCulture, "f/{0:0}", Math.Round(val));
            return string.Format(CultureInfo.InvariantCulture, "f/{0:0.#}", val);
        }

        private static string FormatShutterSpeedFromRational(uint num, uint den)
        {
            if (den == 0 || num == 0) return "";
            double val = (double)num / den;
            if (val <= 0 || val > 36000) return "";
            if (val >= 0.4)
            {
                if (Math.Abs(val - Math.Round(val)) < 0.05)
                    return string.Format(CultureInfo.InvariantCulture, "{0:0}s", Math.Round(val));
                return string.Format(CultureInfo.InvariantCulture, "{0:0.#}s", val);
            }
            double denom = 1.0 / val;
            return string.Format(CultureInfo.InvariantCulture, "1/{0:0}s", Math.Round(denom));
        }

        private static string FormatFocalLength(TiffTagEntry entry, bool littleEndian)
        {
            double val;
            uint num, den;
            if (!TryReadRational(entry, littleEndian, out val, out num, out den) || val <= 0) return "";
            return FormatFocalLengthFromRational(num, den);
        }

        private static string FormatAperture(TiffTagEntry entry, bool littleEndian)
        {
            double val;
            uint num, den;
            if (!TryReadRational(entry, littleEndian, out val, out num, out den) || val <= 0) return "";
            return FormatApertureFromRational(num, den);
        }

        private static string FormatShutterSpeed(TiffTagEntry entry, bool littleEndian)
        {
            double val;
            uint num, den;
            if (!TryReadRational(entry, littleEndian, out val, out num, out den) || val <= 0) return "";
            return FormatShutterSpeedFromRational(num, den);
        }

        private static int ParseXmpRatingFromBuffer(byte[] buf, int offset, int length)
        {
            if (buf == null || length <= 0 || offset < 0 || offset + length > buf.Length) return 0;
            try
            {
                string text = Encoding.UTF8.GetString(buf, offset, length);
                Match m1 = XmpRatingElementRegex.Match(text);
                if (m1.Success)
                {
                    int val;
                    if (int.TryParse(m1.Groups[1].Value, out val) && val >= 1 && val <= 5) return val;
                }
                Match m2 = XmpRatingAttrRegex.Match(text);
                if (m2.Success)
                {
                    int val;
                    if (int.TryParse(m2.Groups[1].Value, out val) && val >= 1 && val <= 5) return val;
                }
            }
            catch { }
            return 0;
        }

        private static byte[] ReadHead(FileStream fs, int maxBytes)
        {
            int toRead = (int)Math.Min(maxBytes, Math.Max(0, fs.Length - fs.Position));
            byte[] buf = new byte[toRead];
            int total = 0;
            while (total < toRead)
            {
                int n = fs.Read(buf, total, toRead - total);
                if (n <= 0) break;
                total += n;
            }
            if (total != toRead) Array.Resize(ref buf, total);
            return buf;
        }
    }
}
