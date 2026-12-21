using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using CleanPC.Pro.Ui;

namespace CleanPC.Pro
{
    public static partial class SelfTest
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        static void Phase7IndexAndIconsTests(string root)
        {
            string work = Path.Combine(root, "phase7-index");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Directory.CreateDirectory(work);

            // 1. VolumeIndex SoA via Win32IndexBuilder (nested dirs + Unicode/emoji filenames + round-trip)
            string subA = Path.Combine(work, "FolderA");
            string subB = Path.Combine(subA, "Sub_日本語");
            string subEmpty = Path.Combine(work, "EmptyChain", "InnerEmpty");
            Directory.CreateDirectory(subB);
            Directory.CreateDirectory(subEmpty);

            string f1 = Path.Combine(subA, "alpha.txt");
            string f2 = Path.Combine(subB, "café_テスト.bin");
            File.WriteAllBytes(f1, new byte[1234]);
            File.WriteAllBytes(f2, new byte[4096]);

            var idx = Win32IndexBuilder.Build(work, null, CancellationToken.None);
            Check("VolumeIndex file count == 2", idx.FileCount == 2, "got " + idx.FileCount);
            Check("VolumeIndex logical total == 5330", idx.LogicalSize[idx.RootIdx] == 5330, "got " + idx.LogicalSize[idx.RootIdx]);
            Check("VolumeIndex EstimateMemoryBytes > 0", idx.EstimateMemoryBytes() > 0, idx.EstimateMemoryBytes().ToString());

            int rF2 = idx.ResolvePathToIndex(f2);
            Check("VolumeIndex ResolvePathToIndex Unicode file", rF2 >= 0, "idx=" + rF2);
            if (rF2 >= 0)
            {
                string rebuilt = idx.BuildPath(rF2);
                Check("VolumeIndex BuildPath round-trip Unicode", string.Equals(rebuilt, f2, StringComparison.OrdinalIgnoreCase), rebuilt);
                Check("VolumeIndex interned extension .bin", idx.GetExtension(rF2) == ".bin", idx.GetExtension(rF2));
            }

            // 2. ApplySingleFileDelete O(depth) update
            int rF1 = idx.ResolvePathToIndex(f1);
            Check("ApplySingleFileDelete returns true", rF1 >= 0 && idx.ApplySingleFileDelete(rF1));
            Check("ApplySingleFileDelete updates root bytes", idx.LogicalSize[idx.RootIdx] == 4096, "got " + idx.LogicalSize[idx.RootIdx]);
            Check("ApplySingleFileDelete updates root FileCount", idx.FileCount == 1, "got " + idx.FileCount);

            // 3. Synthetic $MFT record parser (USA fixup, resident/non-resident/compressed $DATA, $STANDARD_INFORMATION attrs, $REPARSE_POINT, hardlink alias, baseRef extension record)
            const int recSize = 1024;
            byte[] mft = new byte[recSize * 20];
            // Record 5: root dir
            BuildMftDir(mft, 5 * recSize, recSize, 5, ".", 0);
            // Record 16: folder "Cache" under root 5
            BuildMftDir(mft, 16 * recSize, recSize, 5, "Cache", 0);
            // Record 17: folder "Store" under root 5
            BuildMftDir(mft, 17 * recSize, recSize, 5, "Store", 0);
            // Record 18: hardlinked file in Cache (16) AND Store (17), LinkCount=2, non-resident 8192 bytes
            BuildMftFile(mft, 18 * recSize, recSize, 16, "shared.dll", 17, "shared.dll", 2, 8192, 8192, 0x00, false, false, 0);
            // Record 19: reparse junction dir under root 5
            BuildMftDir(mft, 19 * recSize, recSize, 5, "JuncLink", 0x0400, true);

            // Record 10 & 11 (Wait: skip <16). Use Record 12/13? No, MFT skips <16 except 5! Use Record 16+? Let's grow buffer or use 20..22!
            Array.Resize(ref mft, recSize * 24);
            // Record 20: resident file with Offline+Cloud attr (0x00401000) under Cache
            BuildMftFile(mft, 20 * recSize, recSize, 16, "cloud.txt", 0, null, 1, 512, 0, 0x00401000, true, false, 0);
            // Record 21: base file WITHOUT $FILE_NAME (supplied by extension record 22!)
            BuildMftBaseNoName(mft, 21 * recSize, recSize, 4096, 4096);
            // Record 22: extension record patching $FILE_NAME onto baseRec=21 under Store (17)
            BuildMftExtName(mft, 22 * recSize, recSize, 21, 17, "ext_patched.dat");
            // Record 23: compressed file (logical 16384, allocated 4096)
            BuildMftCompressedFile(mft, 23 * recSize, recSize, 16, "comp.bin", 16384, 4096);

            var mftIdx = MftIndexBuilder.ParseSyntheticMftRecords('Z', mft, recSize);
            Check("MftIndexBuilder parsed synthetic records", mftIdx != null && mftIdx.RootIdx >= 0);
            if (mftIdx != null)
            {
                int iShared = mftIdx.ResolvePathToIndex(@"Z:\Cache\shared.dll");
                int iSharedAlias = mftIdx.ResolvePathToIndex(@"Z:\Store\shared.dll");
                Check("MFT hardlink primary & alias resolve to same entryIdx", iShared >= 0 && iShared == iSharedAlias, "pri=" + iShared + " alias=" + iSharedAlias);

                int iCloud = mftIdx.ResolvePathToIndex(@"Z:\Cache\cloud.txt");
                Check("MFT cloud/offline flag detected", iCloud >= 0 && mftIdx.IsOfflineOrCloud(iCloud));
                Check("MFT resident file alloc==0 logical==512", iCloud >= 0 && mftIdx.LogicalSize[iCloud] == 512 && mftIdx.AllocSize[iCloud] == 0);

                int iJunc = mftIdx.ResolvePathToIndex(@"Z:\JuncLink");
                Check("MFT $REPARSE_POINT flag detected", iJunc >= 0 && mftIdx.IsReparse(iJunc));

                int iExt = mftIdx.ResolvePathToIndex(@"Z:\Store\ext_patched.dat");
                Check("MFT extension record name patch preserved", iExt >= 0 && mftIdx.LogicalSize[iExt] == 4096, "idx=" + iExt);

                int iComp = mftIdx.ResolvePathToIndex(@"Z:\Cache\comp.bin");
                Check("MFT compressed alloc size == 4096 (< logical 16384)", iComp >= 0 && mftIdx.LogicalSize[iComp] == 16384 && mftIdx.AllocSize[iComp] == 4096);

                bool allRes;
                var cacheOnly = mftIdx.MeasurePaths(new[] { @"Z:\Cache\shared.dll" }, true, CancellationToken.None, out allRes);
                Check("MFT MeasurePaths 1-of-2 hardlink => SharedExternal=8192, Reclaimable=0",
                    allRes && cacheOnly.SharedExternalBytes == 8192 && cacheOnly.ReclaimableBytes == 0,
                    "shared=" + cacheOnly.SharedExternalBytes + " recl=" + cacheOnly.ReclaimableBytes);

                var bothLinks = mftIdx.MeasurePaths(new[] { @"Z:\Cache\shared.dll", @"Z:\Store\shared.dll" }, true, CancellationToken.None, out allRes);
                Check("MFT MeasurePaths 2-of-2 hardlink => Reclaimable=8192, SharedExternal=0",
                    allRes && bothLinks.ReclaimableBytes == 8192 && bothLinks.SharedExternalBytes == 0,
                    "shared=" + bothLinks.SharedExternalBytes + " recl=" + bothLinks.ReclaimableBytes);
            }

            // 4. Hardlink parity with live CleanOps.MultiSizeEx (real NTFS hardlink)
            string hlDir = Path.Combine(work, "hl-parity");
            string hlA = Path.Combine(hlDir, "a");
            string hlB = Path.Combine(hlDir, "b");
            Directory.CreateDirectory(hlA);
            Directory.CreateDirectory(hlB);
            string orig = Path.Combine(hlA, "data.bin");
            string link = Path.Combine(hlB, "data.bin");
            File.WriteAllBytes(orig, new byte[8192]);
            if (CreateHardLinkW(link, orig, IntPtr.Zero))
            {
                var liveOne = CleanOps.MultiSizeEx(new[] { hlA }, true, CancellationToken.None, null);
                var liveBoth = CleanOps.MultiSizeEx(new[] { hlA, hlB }, true, CancellationToken.None, null);
                Check("Real NTFS hardlink live one-side SharedExternal=8192", liveOne.SharedExternalBytes == 8192 && liveOne.ReclaimableBytes == 0);
                Check("Real NTFS hardlink live both-sides Reclaimable=8192", liveBoth.ReclaimableBytes == 8192 && liveBoth.SharedExternalBytes == 0);
            }
            else
            {
                Check("Real NTFS hardlink skipped (volume unsupported)", true);
            }

            // 5. Reparse / junction safety across index
            string jTarget = Path.Combine(work, "junc-target");
            string jLink = Path.Combine(work, "junc-link");
            Directory.CreateDirectory(jTarget);
            File.WriteAllBytes(Path.Combine(jTarget, "secret.bin"), new byte[99999]);
            RunCmd("cmd.exe", "/c mklink /J \"" + jLink + "\" \"" + jTarget + "\"");
            if (Directory.Exists(jLink))
            {
                var jIdx = Win32IndexBuilder.Build(work, null, CancellationToken.None);
                int jEntry = jIdx.ResolvePathToIndex(jLink);
                Check("Win32IndexBuilder marks junction IsReparse", jEntry >= 0 && jIdx.IsReparse(jEntry));
                Check("Win32IndexBuilder does not descend into junction", jIdx.ResolvePathToIndex(Path.Combine(jLink, "secret.bin")) < 0);
            }
            else
            {
                Check("Junction creation skipped", true);
            }

            // 6. Synthetic USN buffer parser
            byte[] usnBuf = BuildSyntheticUsnBuffer(123456L, 42UL, 5UL, UsnJournalSync.USN_REASON_RENAME_NEW_NAME | UsnJournalSync.USN_REASON_CLOSE, 0x20, "renamed.log");
            long nextUsn;
            var usnRecs = UsnJournalSync.ParseUsnBuffer(usnBuf, usnBuf.Length, out nextUsn);
            Check("USN ParseUsnBuffer nextUsn == 123456", nextUsn == 123456L);
            Check("USN ParseUsnBuffer parsed FRN/Parent/Name",
                usnRecs.Count == 1 && usnRecs[0].Frn == 42UL && usnRecs[0].ParentFrn == 5UL && usnRecs[0].FileName == "renamed.log");

            // 7. Zero-disk-storage & ReleaseAll check
            var beforeFiles = new HashSet<string>(Directory.GetFiles(AppInfo.DataDir), StringComparer.OrdinalIgnoreCase);
            VolumeIndexCache.ReleaseAll(false);
            Check("VolumeIndexCache.ReleaseAll leaves CachedCount==0", VolumeIndexCache.CachedCount == 0);
            var afterFiles = Directory.GetFiles(AppInfo.DataDir);
            bool anyNewIndexFile = afterFiles.Any(f => !beforeFiles.Contains(f));
            Check("VolumeIndex writes zero files to AppInfo.DataDir", !anyNewIndexFile);

            // 8. CleanGuard.IsExcluded fast-path parity
            CleanGuard.SetExclusions(new string[0]);
            Check("CleanGuard.HasExclusions false when empty", !CleanGuard.HasExclusions && !CleanGuard.IsExcluded(f1));
            CleanGuard.SetExclusions(new[] { subA });
            Check("CleanGuard.HasExclusions true and blocks child", CleanGuard.HasExclusions && CleanGuard.IsExcluded(f1) && !CleanGuard.IsExcluded(hlDir));
            CleanGuard.SetExclusions(new string[0]);

            // 9. AppIconCache parsing, extraction & Clear
            string pPath; int pIdx;
            Check("AppIconCache.ParseIconLocation quoted + index",
                AppIconCache.ParseIconLocation("\"C:\\Windows\\System32\\shell32.dll\",31", out pPath, out pIdx) &&
                pPath.EndsWith("shell32.dll", StringComparison.OrdinalIgnoreCase) && pIdx == 31,
                pPath + "," + pIdx);
            string exeOut = AppIconCache.ExtractExeFromCommand("\"C:\\Program Files\\My App\\app.exe\" --flag");
            Check("AppIconCache.ExtractExeFromCommand quoted path", exeOut == @"C:\Program Files\My App\app.exe", exeOut);

            var exeBmp = AppIconCache.ResolveSync(new AppIconRequest { Key = "t:exe", ExePath = AppInfo.ExePath, Fallback = AppIconFallback.App });
            Check("AppIconCache extracts frozen exe BitmapSource", exeBmp != null && exeBmp.IsFrozen && exeBmp.PixelWidth > 0);
            var extBmp = AppIconCache.ResolveSync(new AppIconRequest { Key = "t:txt", Extension = ".txt", Fallback = AppIconFallback.File });
            Check("AppIconCache extracts frozen .txt shell icon", extBmp != null && extBmp.IsFrozen);
            var dirBmp = AppIconCache.GetFallback(AppIconFallback.Folder);
            Check("AppIconCache extracts frozen folder fallback", dirBmp != null && dirBmp.IsFrozen);
            AppIconCache.Clear();
            Check("AppIconCache.Clear resets CachedCount==0", AppIconCache.CachedCount == 0);
        }

        // ---- Synthetic NTFS MFT & USN record builders (test-only) ----
        static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        static void WriteU32(byte[] b, int o, uint v) { for (int i = 0; i < 4; i++) b[o + i] = (byte)(v >> (i * 8)); }
        static void WriteU64(byte[] b, int o, ulong v) { for (int i = 0; i < 8; i++) b[o + i] = (byte)(v >> (i * 8)); }

        static void InitMftHeader(byte[] b, int off, int recSize, ushort hardLinks, ushort flags, ulong baseRef)
        {
            b[off] = (byte)'F'; b[off + 1] = (byte)'I'; b[off + 2] = (byte)'L'; b[off + 3] = (byte)'E';
            ushort usaOff = 48;
            ushort usaCount = (ushort)(recSize / 512 + 1);
            WriteU16(b, off + 4, usaOff);
            WriteU16(b, off + 6, usaCount);
            WriteU16(b, off + 16, hardLinks);
            WriteU16(b, off + 20, 56); // first attr offset
            WriteU16(b, off + 22, flags);
            WriteU64(b, off + 32, baseRef);
            WriteU16(b, off + usaOff, 0x1234); // USN
            WriteU16(b, off + 510, 0x1234);
            WriteU16(b, off + 1022, 0x1234);
        }

        static int AppendStdInfo(byte[] b, int pos, uint attrs)
        {
            WriteU32(b, pos, 0x10);
            WriteU32(b, pos + 4, 72);
            b[pos + 8] = 0; // resident
            WriteU32(b, pos + 16, 48); // content len
            WriteU16(b, pos + 20, 24); // content off
            long ft = DateTime.UtcNow.ToFileTimeUtc();
            WriteU64(b, pos + 24, unchecked((ulong)ft));
            WriteU64(b, pos + 32, unchecked((ulong)ft));
            WriteU32(b, pos + 24 + 32, attrs);
            return pos + 72;
        }

        static int AppendFileName(byte[] b, int pos, ulong parentId, string name, byte ns)
        {
            byte[] nb = Encoding.Unicode.GetBytes(name);
            int cLen = 66 + nb.Length;
            int aLen = (24 + cLen + 7) & ~7;
            WriteU32(b, pos, 0x30);
            WriteU32(b, pos + 4, (uint)aLen);
            b[pos + 8] = 0;
            WriteU32(b, pos + 16, (uint)cLen);
            WriteU16(b, pos + 20, 24);
            WriteU64(b, pos + 24, parentId);
            b[pos + 24 + 64] = (byte)name.Length;
            b[pos + 24 + 65] = ns;
            Buffer.BlockCopy(nb, 0, b, pos + 24 + 66, nb.Length);
            return pos + aLen;
        }

        static void BuildMftDir(byte[] b, int off, int recSize, ulong parentId, string name, uint attrs, bool reparseAttr = false)
        {
            InitMftHeader(b, off, recSize, 1, 0x03, 0);
            int p = off + 56;
            p = AppendStdInfo(b, p, attrs);
            p = AppendFileName(b, p, parentId, name, 1);
            if (reparseAttr)
            {
                WriteU32(b, p, 0xC0);
                WriteU32(b, p + 4, 24);
                p += 24;
            }
            WriteU32(b, p, 0xFFFFFFFF);
        }

        static void BuildMftFile(byte[] b, int off, int recSize, ulong parent1, string name1, ulong parent2, string name2,
            ushort hardLinks, long logical, long alloc, uint attrs, bool resident, bool compressed, ulong baseRef)
        {
            InitMftHeader(b, off, recSize, hardLinks, 0x01, baseRef);
            int p = off + 56;
            p = AppendStdInfo(b, p, attrs);
            p = AppendFileName(b, p, parent1, name1, 1);
            if (!string.IsNullOrEmpty(name2)) p = AppendFileName(b, p, parent2, name2, 1);
            if (resident)
            {
                int aLen = 24 + (int)logical;
                if (aLen > 512) aLen = 24;
                WriteU32(b, p, 0x80);
                WriteU32(b, p + 4, 32);
                b[p + 8] = 0;
                WriteU32(b, p + 16, (uint)logical);
                WriteU16(b, p + 20, 24);
                p += 32;
            }
            else
            {
                int aLen = compressed ? 72 : 64;
                WriteU32(b, p, 0x80);
                WriteU32(b, p + 4, (uint)aLen);
                b[p + 8] = 1; // non-resident
                if (compressed) WriteU16(b, p + 12, 0x0001);
                WriteU64(b, p + 16, 0); // lowestVcn
                WriteU64(b, p + 40, unchecked((ulong)(compressed ? logical : alloc)));
                WriteU64(b, p + 48, unchecked((ulong)logical));
                if (compressed) WriteU64(b, p + 64, unchecked((ulong)alloc));
                p += aLen;
            }
            WriteU32(b, p, 0xFFFFFFFF);
        }

        static void BuildMftBaseNoName(byte[] b, int off, int recSize, long logical, long alloc)
        {
            InitMftHeader(b, off, recSize, 1, 0x01, 0);
            int p = off + 56;
            p = AppendStdInfo(b, p, 0);
            WriteU32(b, p, 0x80);
            WriteU32(b, p + 4, 64);
            b[p + 8] = 1;
            WriteU64(b, p + 40, unchecked((ulong)alloc));
            WriteU64(b, p + 48, unchecked((ulong)logical));
            p += 64;
            WriteU32(b, p, 0xFFFFFFFF);
        }

        static void BuildMftExtName(byte[] b, int off, int recSize, ulong baseRef, ulong parentId, string name)
        {
            InitMftHeader(b, off, recSize, 1, 0x01, baseRef);
            int p = off + 56;
            p = AppendFileName(b, p, parentId, name, 1);
            WriteU32(b, p, 0xFFFFFFFF);
        }

        static void BuildMftCompressedFile(byte[] b, int off, int recSize, ulong parentId, string name, long logical, long compAlloc)
        {
            BuildMftFile(b, off, recSize, parentId, name, 0, null, 1, logical, compAlloc, 0x0800, false, true, 0);
        }

        static byte[] BuildSyntheticUsnBuffer(long nextUsn, ulong frn, ulong parentFrn, uint reason, uint attrs, string fileName)
        {
            byte[] nb = Encoding.Unicode.GetBytes(fileName);
            int recLen = (60 + nb.Length + 7) & ~7;
            byte[] buf = new byte[8 + recLen];
            WriteU64(buf, 0, unchecked((ulong)nextUsn));
            WriteU32(buf, 8, (uint)recLen);
            WriteU16(buf, 12, 2); // MajorVersion 2
            WriteU64(buf, 16, frn);
            WriteU64(buf, 24, parentFrn);
            WriteU32(buf, 48, reason);
            WriteU32(buf, 60, attrs);
            WriteU16(buf, 64, (ushort)nb.Length);
            WriteU16(buf, 66, 60);
            Buffer.BlockCopy(nb, 0, buf, 68, nb.Length);
            return buf;
        }

        static void RunCmd(string exe, string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false });
                if (p != null) { p.WaitForExit(5000); p.Dispose(); }
            }
            catch { }
        }
    }
}
