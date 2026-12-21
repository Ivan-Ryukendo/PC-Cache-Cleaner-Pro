using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace CleanPC.Pro
{
    [Flags]
    public enum VolumeEntryFlags : byte
    {
        None = 0,
        IsDir = 1 << 0,
        IsReparse = 1 << 1,
        IsSystem = 1 << 2,
        IsHidden = 1 << 3,
        IsOfflineOrCloud = 1 << 4,
        IsCompOrSparse = 1 << 5,
        IsDeleted = 1 << 6
    }

    /// <summary>Shared category IDs and theme-safe palette matching DiskAnalyzer.</summary>
    public static class FileCategory
    {
        public const byte Other = 0;
        public const byte Video = 1;
        public const byte Audio = 2;
        public const byte Image = 3;
        public const byte Archive = 4;
        public const byte DiskImage = 5;
        public const byte Database = 6;
        public const byte Executable = 7;
        public const byte CodeText = 8;
        public const byte CacheTemp = 9;
        public const int Count = 10;

        public const string ColorFolderDefault = "#4D6073";

        static readonly string[] Names = {
            "Other", "Video", "Audio", "Image", "Archive",
            "Disk Image", "Database", "Executable", "Code/Text", "Cache/Temp"
        };

        static readonly string[] Colors = {
            "#6B7280", "#4E79A7", "#59A14F", "#9B6A94", "#B8842E",
            "#B05555", "#3A8282", "#6469A0", "#5D8772", "#947454"
        };

        static readonly Dictionary<string, byte> ExtToCat = BuildExtMap();

        static Dictionary<string, byte> BuildExtMap()
        {
            var m = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            Action<byte, string[]> add = (cat, exts) =>
            {
                for (int i = 0; i < exts.Length; i++) m[exts[i]] = cat;
            };
            add(Video, new[] {
                ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".vob", ".3gp", ".ogv"
            });
            add(Audio, new[] {
                ".mp3", ".wav", ".flac", ".aac", ".ogg", ".opus", ".m4a", ".wma", ".aiff", ".mid", ".midi", ".alac", ".ape"
            });
            add(Image, new[] {
                ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".svg", ".ico", ".psd", ".ai", ".raw", ".cr2", ".nef", ".dng", ".exr", ".tga", ".avif"
            });
            add(Archive, new[] {
                ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".zst", ".cab", ".nupkg", ".vsix", ".crx", ".whl", ".jar", ".war", ".tgz", ".lz4", ".lzma", ".ace"
            });
            add(DiskImage, new[] {
                ".iso", ".img", ".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".wim", ".esd", ".swm", ".dmg", ".bin", ".cue", ".nrg"
            });
            add(Database, new[] {
                ".db", ".sqlite", ".sqlite3", ".mdb", ".accdb", ".mdf", ".ldf", ".ndf", ".edb", ".vscdb", ".rdb", ".ibd", ".frm", ".db-wal", ".sqlite-wal", ".db-shm"
            });
            add(Executable, new[] {
                ".exe", ".dll", ".sys", ".msi", ".msp", ".ocx", ".pyd", ".so", ".dylib", ".lib", ".obj", ".pdb", ".node", ".com", ".scr", ".drv", ".cpl", ".efi"
            });
            add(CodeText, new[] {
                ".cs", ".cpp", ".c", ".h", ".hpp", ".py", ".js", ".mjs", ".cjs", ".jsx", ".tsx", ".json", ".xml", ".yaml", ".yml", ".toml", ".ini", ".cfg", ".conf",
                ".md", ".txt", ".csv", ".tsv", ".html", ".htm", ".css", ".scss", ".less", ".sql", ".ps1", ".psm1", ".bat", ".cmd", ".sh", ".rs", ".go", ".java", ".kt",
                ".rb", ".php", ".xaml", ".csproj", ".sln", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".rtf", ".odt", ".ods", ".tex"
            });
            add(CacheTemp, new[] {
                ".tmp", ".temp", ".cache", ".bak", ".old", ".dmp", ".hdmp", ".mdmp", ".log", ".etl", ".evtx", ".chk", ".swp", ".part", ".crdownload", ".partial", ".orig", ".lock"
            });
            return m;
        }

        public static byte ClassifyExt(string extLower)
        {
            if (string.IsNullOrEmpty(extLower)) return Other;
            byte cat;
            return ExtToCat.TryGetValue(extLower, out cat) ? cat : Other;
        }

        public static string NameOf(byte cat)
        {
            return cat < Names.Length ? Names[cat] : Names[0];
        }

        public static string ColorOf(byte cat, bool isDir)
        {
            if (isDir && cat == Other) return ColorFolderDefault;
            return cat < Colors.Length ? Colors[cat] : Colors[0];
        }
    }

    public struct HardlinkAlias
    {
        public int PrimaryIdx;
        public int ParentIdx;
        public uint NameOffset;
        public ushort NameByteLen;
    }

    /// <summary>
    /// Compact, pure-managed Struct-of-Arrays (SoA) volume index for .NET Framework 4.8 (zero unsafe, zero NuGet).
    /// Stores zero managed object references per file and keeps UTF-8 filenames in 64 KB SOH slabs (never LOH).
    /// Never written to disk — lives strictly in RAM while active and can be evicted anytime.
    /// </summary>
    public sealed class VolumeIndex
    {
        public const int SlabSize = 65536; // 64 KB < 85 KB LOH threshold
        const int SlabShift = 16;
        const int SlabMask = SlabSize - 1;
        const long UnixEpochFileTime = 116444736000000000L;
        const long TicksPerSecond = 10000000L;
        static readonly DateTime UnixEpochUtc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public readonly object SyncRoot = new object();

        public char DriveLetter;
        public string RootPath = "";
        public bool IsMftBacked;
        public bool IsUsnSynced;
        public volatile bool IsDirty;
        public ulong UsnJournalId;
        public long LastUsn;
        public DateTime BuiltUtc;
        public DateTime LastUsnSyncUtc;
        public DateTime LastAccessedUtc;
        public string ScanMode = "";
        public long ElapsedMs;
        public int RootIdx;

        public int Count;
        public int DirCount;
        public int FileCount;
        public long HardlinkDedupedCount;

        // Core parallel primitive arrays (0 GC-tracked refs per entry!)
        public int[] ParentIdx;
        public int[] FirstChild;
        public int[] NextSibling;
        public uint[] NameOffset;
        public ushort[] NameByteLen;
        public ushort[] ExtId;
        public byte[] Flags;
        public byte[] LinkCount;
        public uint[] ModTimeSec;
        public uint[] CreateTimeSec;
        public uint[] MftRecNum;
        public long[] LogicalSize;
        public long[] AllocSize;
        public int[] DirFileCount;
        public int[] DirFolderCount;
        public byte[] DirDomCat;

        // Rare >32-bit MFT FRN overflow map (normally null)
        public Dictionary<int, ulong> HighMftRecs;

        // Chunked 64 KB UTF-8 name storage
        public readonly List<byte[]> NameSlabs = new List<byte[]>();
        byte[] _curSlab;
        int _curSlabPos;

        // Interned lowercase extensions (ID 0 = "(no ext)")
        public readonly List<string> ExtNames = new List<string>();
        public readonly List<byte> ExtCategory = new List<byte>();
        readonly Dictionary<string, ushort> _extByName = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<ulong, int> _extHashHead = new Dictionary<ulong, int>(256);
        readonly List<int> _extHashNext = new List<int>();
        readonly List<byte[]> _extUtf8Bytes = new List<byte[]>();

        // Secondary hardlink parent aliases (only for ~1–3% of multi-parent NTFS hardlinks)
        public List<HardlinkAlias> HardlinkAliases;
        public Dictionary<int, List<int>> DirAliasMap;

        // Open-addressed primitive map: uint MftRecNum -> int EntryIdx (-1 = empty, -2 = tombstone)
        public uint[] MftMapKeys;
        public int[] MftMapVals;
        int _mftMapMask;
        int _mftMapCount;
        int _mftMapTombstones;

        // Cached extension summary computed during RecomputeAggregates
        public List<ExtensionSummary> Extensions = new List<ExtensionSummary>();

        // Per-thread scratch buffers for zero-allocation path building & UTF-8 decoding
        [ThreadStatic] static char[] _pathScratch;
        [ThreadStatic] static byte[] _utf8Scratch;

        public VolumeIndex(int initialCapacity = 4096)
        {
            int cap = Math.Max(64, initialCapacity);
            AllocateArrays(cap);
            // Reserve ExtId 0 for no extension / directories
            ExtNames.Add("");
            ExtCategory.Add(FileCategory.Other);
            _extUtf8Bytes.Add(new byte[0]);
            _extHashNext.Add(-1);
            NewSlab();
            BuiltUtc = DateTime.UtcNow;
            LastAccessedUtc = BuiltUtc;
        }

        void AllocateArrays(int cap)
        {
            ParentIdx = new int[cap];
            FirstChild = new int[cap];
            NextSibling = new int[cap];
            NameOffset = new uint[cap];
            NameByteLen = new ushort[cap];
            ExtId = new ushort[cap];
            Flags = new byte[cap];
            LinkCount = new byte[cap];
            ModTimeSec = new uint[cap];
            CreateTimeSec = new uint[cap];
            MftRecNum = new uint[cap];
            LogicalSize = new long[cap];
            AllocSize = new long[cap];
            DirFileCount = new int[cap];
            DirFolderCount = new int[cap];
            DirDomCat = new byte[cap];
        }

        public void EnsureCapacity(int needed)
        {
            int cur = ParentIdx.Length;
            if (needed <= cur) return;
            int next = cur;
            while (next < needed)
            {
                long grown = next < 1048576 ? next * 2L : next + (next / 2L);
                next = grown > int.MaxValue ? int.MaxValue : (int)grown;
                if (next <= cur) { next = needed; break; }
            }
            Array.Resize(ref ParentIdx, next);
            Array.Resize(ref FirstChild, next);
            Array.Resize(ref NextSibling, next);
            Array.Resize(ref NameOffset, next);
            Array.Resize(ref NameByteLen, next);
            Array.Resize(ref ExtId, next);
            Array.Resize(ref Flags, next);
            Array.Resize(ref LinkCount, next);
            Array.Resize(ref ModTimeSec, next);
            Array.Resize(ref CreateTimeSec, next);
            Array.Resize(ref MftRecNum, next);
            Array.Resize(ref LogicalSize, next);
            Array.Resize(ref AllocSize, next);
            Array.Resize(ref DirFileCount, next);
            Array.Resize(ref DirFolderCount, next);
            Array.Resize(ref DirDomCat, next);
        }

        void NewSlab()
        {
            _curSlab = new byte[SlabSize];
            _curSlabPos = 0;
            NameSlabs.Add(_curSlab);
        }

        // ---- Time conversions ----

        public static uint FileTimeToUnixSec(long ft)
        {
            if (ft <= UnixEpochFileTime) return 0;
            long sec = (ft - UnixEpochFileTime) / TicksPerSecond;
            if (sec <= 0) return 0;
            if (sec > uint.MaxValue) return uint.MaxValue;
            return (uint)sec;
        }

        public static uint DateTimeUtcToUnixSec(DateTime utc)
        {
            if (utc == DateTime.MinValue) return 0;
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            long sec = (utc.Ticks - UnixEpochUtc.Ticks) / TicksPerSecond;
            if (sec <= 0) return 0;
            if (sec > uint.MaxValue) return uint.MaxValue;
            return (uint)sec;
        }

        public static DateTime UnixSecToUtcDateTime(uint sec)
        {
            if (sec == 0) return DateTime.MinValue;
            return UnixEpochUtc.AddSeconds(sec);
        }

        public static DateTime UnixSecToLocalDateTime(uint sec)
        {
            if (sec == 0) return DateTime.MinValue;
            return UnixEpochUtc.AddSeconds(sec).ToLocalTime();
        }

        // ---- UTF-8 Name Arena ----

        public void AppendNameUtf8(byte[] src, int offset, int length, out uint nameOffset, out ushort nameLen)
        {
            if (length <= 0)
            {
                nameOffset = 0;
                nameLen = 0;
                return;
            }
            if (length > 65535) length = 65535;
            if (SlabSize - _curSlabPos < length) NewSlab();
            int slabIdx = NameSlabs.Count - 1;
            int pos = _curSlabPos;
            Buffer.BlockCopy(src, offset, _curSlab, pos, length);
            _curSlabPos = pos + length;
            nameOffset = ((uint)slabIdx << SlabShift) | (uint)pos;
            nameLen = (ushort)length;
        }

        public void AppendNameString(string name, out uint nameOffset, out ushort nameLen)
        {
            if (string.IsNullOrEmpty(name))
            {
                nameOffset = 0;
                nameLen = 0;
                return;
            }
            int charLen = name.Length;
            bool pureAscii = true;
            for (int i = 0; i < charLen; i++)
            {
                if (name[i] >= 0x80) { pureAscii = false; break; }
            }
            if (pureAscii)
            {
                if (charLen > 65535) charLen = 65535;
                if (SlabSize - _curSlabPos < charLen) NewSlab();
                int slabIdx = NameSlabs.Count - 1;
                int pos = _curSlabPos;
                var slab = _curSlab;
                for (int i = 0; i < charLen; i++) slab[pos + i] = (byte)name[i];
                _curSlabPos = pos + charLen;
                nameOffset = ((uint)slabIdx << SlabShift) | (uint)pos;
                nameLen = (ushort)charLen;
            }
            else
            {
                int maxBytes = Encoding.UTF8.GetMaxByteCount(charLen);
                if (_utf8Scratch == null || _utf8Scratch.Length < maxBytes)
                    _utf8Scratch = new byte[Math.Max(1024, maxBytes)];
                int written = Encoding.UTF8.GetBytes(name, 0, charLen, _utf8Scratch, 0);
                AppendNameUtf8(_utf8Scratch, 0, written, out nameOffset, out nameLen);
            }
        }

        public void AppendNameUtf16Le(byte[] src, int offset, int charCount, out uint nameOffset, out ushort nameLen)
        {
            if (charCount <= 0)
            {
                nameOffset = 0;
                nameLen = 0;
                return;
            }
            bool pureAscii = true;
            for (int i = 0; i < charCount; i++)
            {
                int p = offset + (i << 1);
                if (src[p + 1] != 0 || src[p] >= 0x80) { pureAscii = false; break; }
            }
            if (pureAscii)
            {
                int len = Math.Min(charCount, 65535);
                if (SlabSize - _curSlabPos < len) NewSlab();
                int slabIdx = NameSlabs.Count - 1;
                int pos = _curSlabPos;
                var slab = _curSlab;
                for (int i = 0; i < len; i++) slab[pos + i] = src[offset + (i << 1)];
                _curSlabPos = pos + len;
                nameOffset = ((uint)slabIdx << SlabShift) | (uint)pos;
                nameLen = (ushort)len;
            }
            else
            {
                int maxBytes = charCount * 3;
                if (_utf8Scratch == null || _utf8Scratch.Length < maxBytes)
                    _utf8Scratch = new byte[Math.Max(1024, maxBytes)];
                string s = Encoding.Unicode.GetString(src, offset, charCount << 1);
                int written = Encoding.UTF8.GetBytes(s, 0, s.Length, _utf8Scratch, 0);
                AppendNameUtf8(_utf8Scratch, 0, written, out nameOffset, out nameLen);
            }
        }

        public string GetName(int idx)
        {
            return GetNameFromOffset(NameOffset[idx], NameByteLen[idx]);
        }

        public string GetNameFromOffset(uint nameOffset, ushort nameLen)
        {
            if (nameLen == 0) return "";
            int slabIdx = (int)(nameOffset >> SlabShift);
            int pos = (int)(nameOffset & SlabMask);
            return Encoding.UTF8.GetString(NameSlabs[slabIdx], pos, nameLen);
        }

        public bool IsDir(int idx) { return (Flags[idx] & (byte)VolumeEntryFlags.IsDir) != 0; }
        public bool IsReparse(int idx) { return (Flags[idx] & (byte)VolumeEntryFlags.IsReparse) != 0; }
        public bool IsSystem(int idx) { return (Flags[idx] & (byte)VolumeEntryFlags.IsSystem) != 0; }
        public bool IsOfflineOrCloud(int idx) { return (Flags[idx] & (byte)VolumeEntryFlags.IsOfflineOrCloud) != 0; }
        public bool IsDeleted(int idx) { return (Flags[idx] & (byte)VolumeEntryFlags.IsDeleted) != 0; }

        public string GetExtension(int idx)
        {
            ushort id = ExtId[idx];
            return id < ExtNames.Count ? ExtNames[id] : "";
        }

        public byte GetCategory(int idx)
        {
            if (IsDir(idx)) return DirDomCat[idx];
            ushort id = ExtId[idx];
            return id < ExtCategory.Count ? ExtCategory[id] : FileCategory.Other;
        }

        // ---- Zero-alloc extension interning directly from UTF-8 slice ----

        public ushort InternExtFromArena(uint nameOffset, ushort nameLen)
        {
            if (nameLen < 2) return 0;
            byte[] slab = NameSlabs[(int)(nameOffset >> SlabShift)];
            int start = (int)(nameOffset & SlabMask);
            return InternExtFromUtf8(slab, start, nameLen);
        }

        public ushort InternExtFromUtf8(byte[] buf, int start, int len)
        {
            int dot = -1;
            for (int i = start + len - 1; i > start; i--)
            {
                if (buf[i] == (byte)'.') { dot = i; break; }
            }
            if (dot <= start || dot >= start + len - 1) return 0;

            int extStart = dot;
            int extLen = start + len - dot;
            if (extLen > 32) return 0;

            // FNV-1a lowercase hash
            ulong hash = 14695981039346656037UL;
            bool pureAscii = true;
            for (int i = 0; i < extLen; i++)
            {
                byte b = buf[extStart + i];
                if (b >= 0x80) { pureAscii = false; break; }
                if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                hash ^= b;
                hash *= 1099511628211UL;
            }

            if (pureAscii)
            {
                int head;
                if (_extHashHead.TryGetValue(hash, out head))
                {
                    int cur = head;
                    while (cur >= 0)
                    {
                        byte[] existing = _extUtf8Bytes[cur];
                        if (existing.Length == extLen)
                        {
                            bool match = true;
                            for (int i = 0; i < extLen; i++)
                            {
                                byte b = buf[extStart + i];
                                if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                                if (existing[i] != b) { match = false; break; }
                            }
                            if (match) return (ushort)cur;
                        }
                        cur = _extHashNext[cur];
                    }
                }

                if (ExtNames.Count >= 65535) return 0;
                byte[] lowerBytes = new byte[extLen];
                for (int i = 0; i < extLen; i++)
                {
                    byte b = buf[extStart + i];
                    if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                    lowerBytes[i] = b;
                }
                string extStr = Encoding.ASCII.GetString(lowerBytes);
                ushort id = (ushort)ExtNames.Count;
                ExtNames.Add(extStr);
                ExtCategory.Add(FileCategory.ClassifyExt(extStr));
                _extByName[extStr] = id;
                _extUtf8Bytes.Add(lowerBytes);
                int prevHead;
                _extHashNext.Add(_extHashHead.TryGetValue(hash, out prevHead) ? prevHead : -1);
                _extHashHead[hash] = id;
                return id;
            }
            else
            {
                string extStr = Encoding.UTF8.GetString(buf, extStart, extLen).ToLowerInvariant();
                ushort existingId;
                if (_extByName.TryGetValue(extStr, out existingId)) return existingId;
                if (ExtNames.Count >= 65535) return 0;
                ushort id = (ushort)ExtNames.Count;
                ExtNames.Add(extStr);
                ExtCategory.Add(FileCategory.ClassifyExt(extStr));
                _extByName[extStr] = id;
                _extUtf8Bytes.Add(Encoding.UTF8.GetBytes(extStr));
                _extHashNext.Add(-1);
                return id;
            }
        }

        // ---- Entry management ----

        public int AddEntry(
            int parentIdx,
            uint nameOffset,
            ushort nameLen,
            ushort extId,
            VolumeEntryFlags flags,
            byte linkCount,
            uint modTimeSec,
            uint createTimeSec,
            uint mftRecNum,
            long logicalSize,
            long allocSize)
        {
            int idx = Count;
            EnsureCapacity(idx + 1);
            ParentIdx[idx] = parentIdx;
            FirstChild[idx] = -1;
            NextSibling[idx] = -1;
            NameOffset[idx] = nameOffset;
            NameByteLen[idx] = nameLen;
            ExtId[idx] = extId;
            Flags[idx] = (byte)flags;
            LinkCount[idx] = linkCount == 0 ? (byte)1 : linkCount;
            ModTimeSec[idx] = modTimeSec;
            CreateTimeSec[idx] = createTimeSec;
            MftRecNum[idx] = mftRecNum;
            LogicalSize[idx] = logicalSize;
            AllocSize[idx] = allocSize;
            DirFileCount[idx] = 0;
            DirFolderCount[idx] = 0;
            DirDomCat[idx] = 0;
            Count = idx + 1;
            return idx;
        }

        public void LinkChild(int parentIdx, int childIdx)
        {
            if (parentIdx < 0 || parentIdx >= Count || childIdx < 0 || childIdx >= Count || parentIdx == childIdx) return;
            ParentIdx[childIdx] = parentIdx;
            NextSibling[childIdx] = FirstChild[parentIdx];
            FirstChild[parentIdx] = childIdx;
        }

        public bool UnlinkChild(int parentIdx, int childIdx)
        {
            if (parentIdx < 0 || parentIdx >= Count) return false;
            int prev = -1;
            int cur = FirstChild[parentIdx];
            int guard = 0;
            while (cur >= 0 && guard++ < Count + 1)
            {
                if (cur == childIdx)
                {
                    if (prev < 0) FirstChild[parentIdx] = NextSibling[cur];
                    else NextSibling[prev] = NextSibling[cur];
                    NextSibling[cur] = -1;
                    return true;
                }
                prev = cur;
                cur = NextSibling[cur];
            }
            return false;
        }

        public void AddHardlinkAlias(int primaryIdx, int parentIdx, uint nameOffset, ushort nameLen)
        {
            if (HardlinkAliases == null) HardlinkAliases = new List<HardlinkAlias>(256);
            int aliasIdx = HardlinkAliases.Count;
            HardlinkAliases.Add(new HardlinkAlias
            {
                PrimaryIdx = primaryIdx,
                ParentIdx = parentIdx,
                NameOffset = nameOffset,
                NameByteLen = nameLen
            });
            if (DirAliasMap == null) DirAliasMap = new Dictionary<int, List<int>>(128);
            List<int> list;
            if (!DirAliasMap.TryGetValue(parentIdx, out list))
            {
                list = new List<int>(2);
                DirAliasMap[parentIdx] = list;
            }
            list.Add(aliasIdx);
        }

        // ---- Open-addressed primitive MFT Record -> EntryIdx map ----

        public void BuildMftMap()
        {
            if (!IsMftBacked) return;
            int size = 64;
            int target = Math.Max(64, (int)(Count * 1.45) + 16);
            while (size < target && size < (1 << 29)) size <<= 1;
            MftMapKeys = new uint[size];
            MftMapVals = new int[size];
            for (int i = 0; i < size; i++) MftMapVals[i] = -1;
            _mftMapMask = size - 1;
            _mftMapCount = 0;
            _mftMapTombstones = 0;

            for (int i = 0; i < Count; i++)
            {
                if (IsDeleted(i)) continue;
                MftMapSet(MftRecNum[i], i);
            }
        }

        static uint HashMftRec(uint k)
        {
            unchecked
            {
                k ^= k >> 16;
                k *= 0x7feb352dU;
                k ^= k >> 15;
                k *= 0x846ca68bU;
                k ^= k >> 16;
                return k;
            }
        }

        public bool MftMapTryGet(uint recNum, out int entryIdx)
        {
            if (MftMapVals == null) { entryIdx = -1; return false; }
            int slot = (int)(HashMftRec(recNum) & (uint)_mftMapMask);
            int probes = 0;
            int len = MftMapVals.Length;
            while (probes < len)
            {
                int val = MftMapVals[slot];
                if (val == -1) { entryIdx = -1; return false; }
                if (val >= 0 && MftMapKeys[slot] == recNum) { entryIdx = val; return true; }
                slot = (slot + 1) & _mftMapMask;
                probes++;
            }
            entryIdx = -1;
            return false;
        }

        public void MftMapSet(uint recNum, int entryIdx)
        {
            if (MftMapVals == null) BuildMftMap();
            if ((_mftMapCount + _mftMapTombstones + 1) * 10 >= MftMapVals.Length * 7)
                RebuildMftMap();

            int slot = (int)(HashMftRec(recNum) & (uint)_mftMapMask);
            int firstTombstone = -1;
            while (true)
            {
                int val = MftMapVals[slot];
                if (val == -1)
                {
                    int dst = firstTombstone >= 0 ? firstTombstone : slot;
                    if (firstTombstone >= 0) _mftMapTombstones--;
                    MftMapKeys[dst] = recNum;
                    MftMapVals[dst] = entryIdx;
                    _mftMapCount++;
                    return;
                }
                if (val == -2)
                {
                    if (firstTombstone < 0) firstTombstone = slot;
                }
                else if (MftMapKeys[slot] == recNum)
                {
                    MftMapVals[slot] = entryIdx;
                    return;
                }
                slot = (slot + 1) & _mftMapMask;
            }
        }

        public void MftMapRemove(uint recNum)
        {
            if (MftMapVals == null) return;
            int slot = (int)(HashMftRec(recNum) & (uint)_mftMapMask);
            int probes = 0;
            int len = MftMapVals.Length;
            while (probes < len)
            {
                int val = MftMapVals[slot];
                if (val == -1) return;
                if (val >= 0 && MftMapKeys[slot] == recNum)
                {
                    MftMapVals[slot] = -2;
                    _mftMapCount--;
                    _mftMapTombstones++;
                    return;
                }
                slot = (slot + 1) & _mftMapMask;
                probes++;
            }
        }

        void RebuildMftMap()
        {
            int newSize = MftMapVals.Length;
            if ((_mftMapCount + 1) * 10 >= newSize * 6 && newSize < (1 << 29)) newSize <<= 1;
            var oldKeys = MftMapKeys;
            var oldVals = MftMapVals;
            MftMapKeys = new uint[newSize];
            MftMapVals = new int[newSize];
            for (int i = 0; i < newSize; i++) MftMapVals[i] = -1;
            _mftMapMask = newSize - 1;
            _mftMapCount = 0;
            _mftMapTombstones = 0;
            for (int i = 0; i < oldVals.Length; i++)
            {
                if (oldVals[i] >= 0) MftMapSet(oldKeys[i], oldVals[i]);
            }
        }

        // ---- Zero-allocation name matching ----

        public bool NameEqualsIgnoreCase(int idx, string target)
        {
            return NameEqualsIgnoreCase(NameOffset[idx], NameByteLen[idx], target);
        }

        public bool NameEqualsIgnoreCase(uint nameOffset, ushort nameLen, string target)
        {
            if (target == null) return false;
            if (nameLen == 0) return target.Length == 0;
            byte[] slab = NameSlabs[(int)(nameOffset >> SlabShift)];
            int start = (int)(nameOffset & SlabMask);
            if (target.Length == nameLen)
            {
                bool allAscii = true;
                for (int i = 0; i < nameLen; i++)
                {
                    byte b = slab[start + i];
                    char c = target[i];
                    if (b >= 0x80 || c >= 0x80) { allAscii = false; break; }
                    if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                    if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                    if (b != (byte)c) return false;
                }
                if (allAscii) return true;
            }
            else
            {
                bool allAscii = true;
                for (int i = 0; i < nameLen; i++) { if (slab[start + i] >= 0x80) { allAscii = false; break; } }
                if (allAscii) return false;
            }
            return string.Equals(Encoding.UTF8.GetString(slab, start, nameLen), target, StringComparison.OrdinalIgnoreCase);
        }

        public bool NameStartsWithIgnoreCase(int idx, string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return true;
            ushort nameLen = NameByteLen[idx];
            if (nameLen == 0) return false;
            uint nameOffset = NameOffset[idx];
            byte[] slab = NameSlabs[(int)(nameOffset >> SlabShift)];
            int start = (int)(nameOffset & SlabMask);
            if (nameLen >= prefix.Length)
            {
                bool allAscii = true;
                for (int i = 0; i < prefix.Length; i++)
                {
                    byte b = slab[start + i];
                    char c = prefix[i];
                    if (b >= 0x80 || c >= 0x80) { allAscii = false; break; }
                    if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                    if (c >= 'A' && c <= 'Z') c = (char)(c + 32);
                    if (b != (byte)c) return false;
                }
                if (allAscii) return true;
            }
            return GetName(idx).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        public bool NameMatchesWildcard(int idx, string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            ushort nameLen = NameByteLen[idx];
            uint nameOffset = NameOffset[idx];
            byte[] slab = NameSlabs[(int)(nameOffset >> SlabShift)];
            int start = (int)(nameOffset & SlabMask);

            bool allAscii = true;
            for (int i = 0; i < nameLen; i++) { if (slab[start + i] >= 0x80) { allAscii = false; break; } }
            if (allAscii)
            {
                for (int i = 0; i < pattern.Length; i++) { if (pattern[i] >= 0x80) { allAscii = false; break; } }
            }
            if (!allAscii) return DiskAnalyzer.MatchesWildcard(GetName(idx), pattern);

            int ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
            int pLen = pattern.Length;
            while (ti < nameLen)
            {
                byte b = slab[start + ti];
                if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                if (pi < pLen)
                {
                    char pc = pattern[pi];
                    if (pc >= 'A' && pc <= 'Z') pc = (char)(pc + 32);
                    if (pc == '?' || (byte)pc == b) { ti++; pi++; continue; }
                    if (pc == '*') { starIdx = pi; matchIdx = ti; pi++; continue; }
                }
                if (starIdx != -1) { pi = starIdx + 1; matchIdx++; ti = matchIdx; }
                else return false;
            }
            while (pi < pLen && pattern[pi] == '*') pi++;
            return pi == pLen;
        }

        // ---- Lazy Path Building & Resolution ----

        public string BuildPath(int idx)
        {
            if (idx < 0 || idx >= Count) return "";
            if (idx == RootIdx) return RootPath;

            // Collect ancestor chain indices (bounded by 512)
            int[] chain = new int[32];
            int depth = 0;
            int cur = idx;
            while (cur >= 0 && cur != RootIdx && depth < 512)
            {
                if (depth == chain.Length) Array.Resize(ref chain, chain.Length * 2);
                chain[depth++] = cur;
                cur = ParentIdx[cur];
            }

            if (_pathScratch == null || _pathScratch.Length < 1024) _pathScratch = new char[1024];
            var buf = _pathScratch;
            int pos = 0;

            string root = RootPath;
            int rootLen = root.Length;
            EnsureCharBuf(ref buf, rootLen + 16);
            root.CopyTo(0, buf, 0, rootLen);
            pos = rootLen;

            for (int i = depth - 1; i >= 0; i--)
            {
                if (pos > 0 && buf[pos - 1] != '\\')
                {
                    EnsureCharBuf(ref buf, pos + 1);
                    buf[pos++] = '\\';
                }
                int nodeIdx = chain[i];
                uint nOff = NameOffset[nodeIdx];
                ushort nLen = NameByteLen[nodeIdx];
                if (nLen == 0) continue;
                byte[] slab = NameSlabs[(int)(nOff >> SlabShift)];
                int sPos = (int)(nOff & SlabMask);

                bool allAscii = true;
                for (int k = 0; k < nLen; k++) { if (slab[sPos + k] >= 0x80) { allAscii = false; break; } }
                if (allAscii)
                {
                    EnsureCharBuf(ref buf, pos + nLen);
                    for (int k = 0; k < nLen; k++) buf[pos + k] = (char)slab[sPos + k];
                    pos += nLen;
                }
                else
                {
                    int maxChars = Encoding.UTF8.GetMaxCharCount(nLen);
                    EnsureCharBuf(ref buf, pos + maxChars);
                    pos += Encoding.UTF8.GetChars(slab, sPos, nLen, buf, pos);
                }
            }
            _pathScratch = buf;
            return new string(buf, 0, pos);
        }

        static void EnsureCharBuf(ref char[] buf, int needed)
        {
            if (buf.Length >= needed) return;
            int next = buf.Length * 2;
            while (next < needed) next *= 2;
            Array.Resize(ref buf, next);
        }

        public int ResolvePathToIndex(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return -1;
            string root = RootPath.TrimEnd('\\');
            string norm = fullPath.Trim().Replace('/', '\\').TrimEnd('\\');
            if (norm.Length == 2 && norm[1] == ':') norm += "\\";
            string rootNorm = root.Length == 2 && root[1] == ':' ? root + "\\" : root;

            if (string.Equals(norm, rootNorm, StringComparison.OrdinalIgnoreCase))
                return RootIdx;

            string prefix = rootNorm.EndsWith("\\") ? rootNorm : rootNorm + "\\";
            if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return -1;

            string rel = norm.Substring(prefix.Length);
            if (rel.Length == 0) return RootIdx;

            string[] segs = rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            int cur = RootIdx;
            for (int si = 0; si < segs.Length; si++)
            {
                string seg = segs[si];
                int found = -1;
                int ch = FirstChild[cur];
                int guard = 0;
                while (ch >= 0 && guard++ < Count + 1)
                {
                    if (!IsDeleted(ch) && NameEqualsIgnoreCase(ch, seg))
                    {
                        found = ch;
                        break;
                    }
                    ch = NextSibling[ch];
                }
                if (found < 0 && DirAliasMap != null)
                {
                    List<int> aliases;
                    if (DirAliasMap.TryGetValue(cur, out aliases))
                    {
                        for (int ai = 0; ai < aliases.Count; ai++)
                        {
                            var al = HardlinkAliases[aliases[ai]];
                            if (!IsDeleted(al.PrimaryIdx) && NameEqualsIgnoreCase(al.NameOffset, al.NameByteLen, seg))
                            {
                                found = al.PrimaryIdx;
                                break;
                            }
                        }
                    }
                }
                if (found < 0) return -1;
                cur = found;
            }
            return cur;
        }

        // ---- Aggregation ----

        public void RecomputeAggregates()
        {
            if (Count == 0 || RootIdx < 0 || RootIdx >= Count) return;

            var visited = new bool[Count];
            var order = new int[Math.Max(64, Count)];
            int orderCount = 0;
            var queue = new int[Math.Max(64, Count / 8)];
            int qHead = 0, qTail = 0;

            visited[RootIdx] = true;
            queue[qTail++] = RootIdx;

            int extCountLen = ExtNames.Count;
            var extFiles = new long[extCountLen];
            var extLogical = new long[extCountLen];
            var extAlloc = new long[extCountLen];

            int totalFiles = 0, totalFolders = 0;

            while (qHead < qTail)
            {
                int d = queue[qHead++];
                if (orderCount == order.Length) Array.Resize(ref order, order.Length * 2);
                order[orderCount++] = d;

                if (IsReparse(d) && d != RootIdx) continue; // Never aggregate inside reparse points

                int ch = FirstChild[d];
                while (ch >= 0)
                {
                    if (!IsDeleted(ch))
                    {
                        if (IsDir(ch))
                        {
                            if (!visited[ch])
                            {
                                visited[ch] = true;
                                totalFolders++;
                                if (qTail == queue.Length) Array.Resize(ref queue, queue.Length * 2);
                                queue[qTail++] = ch;
                            }
                        }
                        else
                        {
                            totalFiles++;
                            ushort eid = ExtId[ch];
                            if (eid < extCountLen)
                            {
                                extFiles[eid]++;
                                extLogical[eid] += LogicalSize[ch];
                                extAlloc[eid] += AllocSize[ch];
                            }
                        }
                    }
                    ch = NextSibling[ch];
                }
            }

            // Bottom-up pass using reverse BFS order
            var catTotals = new long[FileCategory.Count];
            for (int i = orderCount - 1; i >= 0; i--)
            {
                int d = order[i];
                if (IsReparse(d) && d != RootIdx)
                {
                    LogicalSize[d] = 0;
                    AllocSize[d] = 0;
                    DirFileCount[d] = 0;
                    DirFolderCount[d] = 0;
                    DirDomCat[d] = FileCategory.Other;
                    continue;
                }

                long sizeSum = 0, allocSum = 0;
                int fSum = 0, dSum = 0;
                uint latest = ModTimeSec[d];
                Array.Clear(catTotals, 0, catTotals.Length);

                int ch = FirstChild[d];
                while (ch >= 0)
                {
                    if (!IsDeleted(ch))
                    {
                        if (IsDir(ch))
                        {
                            if (!IsReparse(ch))
                            {
                                sizeSum += LogicalSize[ch];
                                allocSum += AllocSize[ch];
                                fSum += DirFileCount[ch];
                                dSum += 1 + DirFolderCount[ch];
                                if (ModTimeSec[ch] > latest) latest = ModTimeSec[ch];
                                byte cat = DirDomCat[ch];
                                if (cat < catTotals.Length)
                                    catTotals[cat] += AllocSize[ch] > 0 ? AllocSize[ch] : LogicalSize[ch];
                            }
                            else
                            {
                                dSum += 1;
                            }
                        }
                        else
                        {
                            sizeSum += LogicalSize[ch];
                            allocSum += AllocSize[ch];
                            fSum += 1;
                            if (ModTimeSec[ch] > latest) latest = ModTimeSec[ch];
                            ushort eid = ExtId[ch];
                            byte cat = eid < ExtCategory.Count ? ExtCategory[eid] : FileCategory.Other;
                            if (cat < catTotals.Length)
                                catTotals[cat] += AllocSize[ch] > 0 ? AllocSize[ch] : LogicalSize[ch];
                        }
                    }
                    ch = NextSibling[ch];
                }

                LogicalSize[d] = sizeSum;
                AllocSize[d] = allocSum;
                DirFileCount[d] = fSum;
                DirFolderCount[d] = dSum;
                ModTimeSec[d] = latest;

                byte domCat = FileCategory.Other;
                long domBytes = 0;
                for (byte c = 0; c < catTotals.Length; c++)
                {
                    if (catTotals[c] > domBytes) { domBytes = catTotals[c]; domCat = c; }
                }
                DirDomCat[d] = domCat;
            }

            DirCount = totalFolders;
            FileCount = totalFiles;

            double rootBasis = AllocSize[RootIdx] > 0 ? AllocSize[RootIdx] : LogicalSize[RootIdx];
            var extList = new List<ExtensionSummary>(64);
            for (int e = 0; e < extCountLen; e++)
            {
                if (extFiles[e] == 0) continue;
                byte cat = ExtCategory[e];
                double w = AllocSize[RootIdx] > 0 ? extAlloc[e] : extLogical[e];
                extList.Add(new ExtensionSummary
                {
                    Extension = e == 0 ? "(no ext)" : ExtNames[e],
                    Category = FileCategory.NameOf(cat),
                    ColorHex = FileCategory.ColorOf(cat, false),
                    FileCount = extFiles[e],
                    TotalBytes = extLogical[e],
                    AllocatedBytes = extAlloc[e],
                    PercentOfDrive = rootBasis > 0 ? Math.Min(100.0, w * 100.0 / rootBasis) : 0.0
                });
            }
            extList.Sort((a, b) =>
            {
                int cmp = b.AllocatedBytes.CompareTo(a.AllocatedBytes);
                return cmp != 0 ? cmp : b.TotalBytes.CompareTo(a.TotalBytes);
            });
            Extensions = extList;
        }

        // ---- Fast Queries & Single-File Delete ----

        public long EstimateMemoryBytes()
        {
            long bytes = 0;
            if (ParentIdx != null) bytes += ParentIdx.LongLength * 4;
            if (FirstChild != null) bytes += FirstChild.LongLength * 4;
            if (NextSibling != null) bytes += NextSibling.LongLength * 4;
            if (NameOffset != null) bytes += NameOffset.LongLength * 4;
            if (NameByteLen != null) bytes += NameByteLen.LongLength * 2;
            if (ExtId != null) bytes += ExtId.LongLength * 2;
            if (Flags != null) bytes += Flags.LongLength;
            if (LinkCount != null) bytes += LinkCount.LongLength;
            if (ModTimeSec != null) bytes += ModTimeSec.LongLength * 4;
            if (CreateTimeSec != null) bytes += CreateTimeSec.LongLength * 4;
            if (MftRecNum != null) bytes += MftRecNum.LongLength * 4;
            if (LogicalSize != null) bytes += LogicalSize.LongLength * 8;
            if (AllocSize != null) bytes += AllocSize.LongLength * 8;
            if (DirFileCount != null) bytes += DirFileCount.LongLength * 4;
            if (DirFolderCount != null) bytes += DirFolderCount.LongLength * 4;
            if (DirDomCat != null) bytes += DirDomCat.LongLength;
            bytes += (long)NameSlabs.Count * SlabSize;
            if (HardlinkAliases != null) bytes += HardlinkAliases.Count * 16L;
            if (MftMapKeys != null) bytes += MftMapKeys.LongLength * 4;
            if (MftMapVals != null) bytes += MftMapVals.LongLength * 4;
            return bytes;
        }

        public bool TryGetDirSize(string path, out long logicalBytes, out long allocBytes)
        {
            logicalBytes = 0;
            allocBytes = 0;
            lock (SyncRoot)
            {
                int idx = ResolvePathToIndex(path);
                if (idx < 0 || IsDeleted(idx) || IsReparse(idx)) return false;
                logicalBytes = LogicalSize[idx];
                allocBytes = AllocSize[idx];
                return true;
            }
        }

        public bool TryGetDirSizeAndLatestMod(string path, out long logicalBytes, out long allocBytes, out DateTime latestModUtc)
        {
            logicalBytes = 0;
            allocBytes = 0;
            latestModUtc = DateTime.MinValue;
            lock (SyncRoot)
            {
                int idx = ResolvePathToIndex(path);
                if (idx < 0 || IsDeleted(idx) || IsReparse(idx)) return false;
                logicalBytes = LogicalSize[idx];
                allocBytes = AllocSize[idx];
                latestModUtc = UnixSecToUtcDateTime(ModTimeSec[idx]);
                return true;
            }
        }

        public SizeStats MeasurePaths(IEnumerable<string> paths, bool checkHardlinks, CancellationToken ct, out bool allResolved)
        {
            var stats = new SizeStats();
            allResolved = true;
            if (checkHardlinks && !IsMftBacked)
            {
                allResolved = false;
                return stats;
            }

            lock (SyncRoot)
            {
                bool hasExcl = CleanGuard.HasExclusions;
                if (!checkHardlinks && !hasExcl)
                {
                    foreach (var p in paths)
                    {
                        if (ct.IsCancellationRequested) break;
                        int idx = ResolvePathToIndex(p);
                        if (idx < 0)
                        {
                            if (File.Exists(p) || Directory.Exists(p)) { allResolved = false; return stats; }
                            continue;
                        }
                        if (IsDeleted(idx) || IsReparse(idx)) continue;
                        long sz = LogicalSize[idx];
                        stats.LogicalBytes += sz;
                        stats.UniqueBytes += sz;
                        stats.ReclaimableBytes += sz;
                    }
                    return stats;
                }

                Dictionary<uint, long[]> inodes = checkHardlinks ? new Dictionary<uint, long[]>(256) : null;
                var stack = new Stack<int>(64);
                foreach (var p in paths)
                {
                    if (ct.IsCancellationRequested) break;
                    int idx = ResolvePathToIndex(p);
                    if (idx < 0)
                    {
                        if (File.Exists(p) || Directory.Exists(p)) { allResolved = false; return stats; }
                        continue;
                    }
                    if (IsDeleted(idx) || IsReparse(idx)) continue;
                    if (!IsDir(idx))
                    {
                        AddMeasureFile(idx, inodes, ref stats);
                        continue;
                    }
                    if (hasExcl && CleanGuard.IsExcluded(BuildPath(idx))) continue;
                    stack.Push(idx);
                    while (stack.Count > 0)
                    {
                        if (ct.IsCancellationRequested) break;
                        int d = stack.Pop();
                        int ch = FirstChild[d];
                        while (ch >= 0)
                        {
                            if (!IsDeleted(ch) && !IsReparse(ch))
                            {
                                if (IsDir(ch))
                                {
                                    if (!hasExcl || !CleanGuard.IsExcluded(BuildPath(ch)))
                                        stack.Push(ch);
                                }
                                else
                                {
                                    AddMeasureFile(ch, inodes, ref stats);
                                }
                            }
                            ch = NextSibling[ch];
                        }
                        if (inodes != null && DirAliasMap != null)
                        {
                            List<int> aliases;
                            if (DirAliasMap.TryGetValue(d, out aliases))
                            {
                                for (int ai = 0; ai < aliases.Count; ai++)
                                {
                                    var al = HardlinkAliases[aliases[ai]];
                                    int pri = al.PrimaryIdx;
                                    if (IsDeleted(pri) || IsReparse(pri) || IsDir(pri)) continue;
                                    AddMeasureFile(pri, inodes, ref stats);
                                }
                            }
                        }
                    }
                }

                if (inodes != null)
                {
                    foreach (var rec in inodes.Values)
                    {
                        long sz = rec[0], totalLinks = rec[1], seen = rec[2];
                        if (totalLinks > 1) stats.HardlinkedFiles++;
                        if (totalLinks <= 1 || seen >= totalLinks) stats.ReclaimableBytes += sz;
                        else stats.SharedExternalBytes += sz;
                    }
                }
            }
            return stats;
        }

        void AddMeasureFile(int fileIdx, Dictionary<uint, long[]> inodes, ref SizeStats stats)
        {
            long len = LogicalSize[fileIdx];
            stats.LogicalBytes += len;
            if (inodes == null)
            {
                stats.UniqueBytes += len;
                stats.ReclaimableBytes += len;
                return;
            }
            uint recNum = MftRecNum[fileIdx];
            long totalLinks = LinkCount[fileIdx];
            if (totalLinks <= 0) totalLinks = 1;
            long[] rec;
            if (!inodes.TryGetValue(recNum, out rec))
            {
                inodes[recNum] = new long[] { len, totalLinks, 1 };
                stats.UniqueBytes += len;
            }
            else
            {
                rec[2]++;
                if (totalLinks > rec[1]) rec[1] = totalLinks;
            }
        }

        /// <summary>O(depth) single-file delete update (eliminates full-tree refresh after recycling a file).</summary>
        public bool ApplySingleFileDelete(int entryIdx)
        {
            lock (SyncRoot)
            {
                if (entryIdx < 0 || entryIdx >= Count || entryIdx == RootIdx) return false;
                if (IsDeleted(entryIdx) || IsDir(entryIdx)) return false;

                int parent = ParentIdx[entryIdx];
                long dLogical = LogicalSize[entryIdx];
                long dAlloc = AllocSize[entryIdx];

                UnlinkChild(parent, entryIdx);
                Flags[entryIdx] |= (byte)VolumeEntryFlags.IsDeleted;
                MftMapRemove(MftRecNum[entryIdx]);
                if (FileCount > 0) FileCount--;

                int cur = parent;
                int guard = 0;
                while (cur >= 0 && guard++ < 512)
                {
                    LogicalSize[cur] = Math.Max(0, LogicalSize[cur] - dLogical);
                    AllocSize[cur] = Math.Max(0, AllocSize[cur] - dAlloc);
                    if (DirFileCount[cur] > 0) DirFileCount[cur]--;
                    if (cur == RootIdx) break;
                    cur = ParentIdx[cur];
                }
                return true;
            }
        }

        public bool ApplySingleFileDeleteByPath(string path)
        {
            lock (SyncRoot)
            {
                int idx = ResolvePathToIndex(path);
                return idx >= 0 && ApplySingleFileDelete(idx);
            }
        }

        /// <summary>Propagates a byte/file/folder delta up to RootIdx (used by UsnJournalSync).</summary>
        public void PropagateDelta(int startDirIdx, long dLogical, long dAlloc, int dFiles, int dFolders)
        {
            int cur = startDirIdx;
            int guard = 0;
            while (cur >= 0 && cur < Count && guard++ < 512)
            {
                LogicalSize[cur] = Math.Max(0, LogicalSize[cur] + dLogical);
                AllocSize[cur] = Math.Max(0, AllocSize[cur] + dAlloc);
                DirFileCount[cur] = Math.Max(0, DirFileCount[cur] + dFiles);
                DirFolderCount[cur] = Math.Max(0, DirFolderCount[cur] + dFolders);
                if (cur == RootIdx) break;
                cur = ParentIdx[cur];
            }
        }
    }
}
