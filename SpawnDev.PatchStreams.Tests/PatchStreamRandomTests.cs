// Long random mixes of everything a PatchStream can do, compared with a plain byte array after every step.

using NUnit.Framework;
using SpawnDev.PatchStreams;

namespace SpawnDev.PatchStreams.Tests;

[TestFixture]
public class PatchStreamRandomTests
{
    static byte[] All(PatchStream s) { var b = new byte[s.Length]; s.Position = 0; int n = 0; while (n < b.Length) { int r = s.Read(b, n, b.Length - n); Assert.That(r, Is.GreaterThan(0), $"read stops at {n} of {b.Length}"); n += r; } Assert.That(s.Read(new byte[4], 0, 4), Is.Zero, "nothing behind the end"); return b; }
    static byte[] Bytes(Random r, int n) { var b = new byte[n]; r.NextBytes(b); return b; }
    static byte[] Replace(byte[] b, int at, int remove, byte[] add) => [.. b[..at], .. add, .. b[(at + remove)..]];

    [Test]
    public void AnyMixOfEdits([Range(1, 40)] int seed)
    {
        var r = new Random(seed); var now = Bytes(r, r.Next(200)); var s = new PatchStream(new MemoryStream(now.ToArray())); var log = new List<string>();
        var history = new List<(string Id, byte[] Data)> { (s.PatchId, now) }; var kept = new List<(PatchStream Stream, byte[] Data, int Step)>(); int place = 0;
        // what a stream says about a change: which bytes may differ now, and which steps can no longer be redone
        var said = new List<(List<ByteRange> Regions, List<string> Discarded)>(); void Heard(PatchStream _, IEnumerable<Patch> discarded, IEnumerable<ByteRange> regions) => said.Add((regions.ToList(), discarded.Select(p => p.Id).ToList())); s.OnChanged += Heard;
        for (int step = 0; step < 120; step++)
        {
            said.Clear(); var was = now; var stream = s; List<string> couldBeRedone = history.Skip(place + 1).Select(h => h.Id).ToList();
            int at = r.Next(now.Length + 1), size = r.Next(now.Length - at + 1), what = r.Next(14); if (r.Next(3) > 0) size = Math.Min(size, r.Next(20)); var add = Bytes(r, r.Next(4) == 0 ? 0 : r.Next(30)); var before = s.PatchId; byte[] want = now; long position = -1; log.Add($"{what}({at},{size},{add.Length})");
            void Same(byte[] a, byte[] b, string of) { if (!a.AsSpan().SequenceEqual(b)) Assert.Fail($"seed {seed}, step {step}, {of}: {a.Length} bytes, wanted {b.Length}; the last: {string.Join(" ", log.TakeLast(6))}"); }
            try
            {
                if (what is 0 or 1) { s.Position = at; s.Insert(add); want = Replace(now, at, 0, add); position = at + add.Length; }
                else if (what == 2) { s.Position = at; s.Insert(add, size); want = Replace(now, at, size, add); position = at + add.Length; }
                else if (what == 3) { s.Position = at; s.Write(add, 0, add.Length); want = Replace(now, at, Math.Min(add.Length, now.Length - at), add); position = at + add.Length; }
                else if (what == 4) { s.Position = at; s.Delete(size); want = Replace(now, at, size, []); position = at; }
                else if (what == 5) { s.Delete(at, size); want = Replace(now, at, size, []); }
                else if (what == 6) { var more = Bytes(r, 5); s.Splice(at, size, new MemoryStream(add), new MemoryStream(more), s.Slice(0, Math.Min(3, now.Length))); want = Replace(now, at, size, [.. add, .. more, .. now.Take(3)]); }
                else if (what == 7) kept.Add((s.Slice(at, size), now[at..(at + size)], step));
                else if (what == 8) kept.Add((s.SnapShot(r.Next(2) == 0), now, step));
                else if (what is 9 or 10) { int to = r.Next(history.Count); if (r.Next(2) == 0) to = Math.Clamp(place + (what == 9 ? -1 : 1), 0, history.Count - 1); Assert.That(s.Restore(history[to].Id)); place = to; now = want = history[to].Data; }
                else if (what == 11 && kept.Count > 0) { var k = kept[r.Next(kept.Count)]; int from = r.Next(k.Data.Length + 1), length = r.Next(k.Data.Length - from + 1); kept.Add((k.Stream.Slice(from, length), k.Data[from..(from + length)], step)); }      // a slice of a slice
                else if (what == 12 && kept.Count > 0)
                {
                    // go on with a slice, or a snapshot's copy: it is a stream like any other, and what it was cut from stays as it is
                    kept.Add((s.SnapShot(false), now, step)); var k = kept[r.Next(kept.Count)]; int from = r.Next(k.Data.Length + 1); s = k.Stream.Slice(from, k.Data.Length - from); now = want = k.Data[from..]; history = [(s.PatchId, now)]; place = 0; before = s.PatchId;
                }
                else { var buffer = new byte[size + 3]; s.Position = at; int n = s.ReadAsync(buffer, 1, size).Result; Assert.That(n == size || n > 0, $"read {n} of {size}"); Same(buffer[1..(1 + n)], now[at..(at + n)], "a part"); Assert.That(s.Position, Is.EqualTo(at + n)); }
                if (position >= 0) Assert.That(s.Position, Is.EqualTo(position), $"seed {seed}, step {step}: position after {log[^1]}");
            }
            catch (Exception e) when (e is not (AssertionException or MultipleAssertException)) { Assert.Fail($"seed {seed}, step {step}, {log[^1]} on {now.Length} bytes: {e.GetType().Name} {e.Message} {e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("PatchStream."))?.Trim()}"); }
            if (stream != s) { stream.OnChanged -= Heard; s.OnChanged += Heard; }
            else if (s.PatchId == before) Assert.That(said, Is.Empty, $"seed {seed}, step {step}: nothing changed");
            else
            {
                Assert.That(said, Has.Count.EqualTo(1), $"seed {seed}, step {step}, {log[^1]}: one change, said once"); var regions = said[0].Regions; int longest = Math.Max(was.Length, want.Length);
                for (int i = 0; i < longest; i++) if ((i >= was.Length || i >= want.Length || was[i] != want[i]) && !regions.Any(x => i >= x.Start && i < x.EndPos)) Assert.Fail($"seed {seed}, step {step}, {log[^1]}: byte {i} is another one, and the regions are {string.Join(" ", regions.Select(x => $"{x.Start}-{x.EndPos}"))}; {was.Length} bytes before, {want.Length} now");
                for (int i = 1; i < regions.Count; i++) Assert.That(regions[i].Start, Is.GreaterThanOrEqualTo(regions[i - 1].EndPos), "in order, and none over another");
                if (what == 3) Assert.That((regions[0].Start, regions[0].Size), Is.EqualTo(((long)at, (long)add.Length)), $"seed {seed}, step {step}: a write says no more than what it wrote");
                Assert.That(said[0].Discarded, Is.EqualTo(what is 9 or 10 ? [] : couldBeRedone), $"seed {seed}, step {step}, {log[^1]}: the steps that are gone");
            }
            if (s.PatchId != before && what < 9) { history.RemoveRange(place + 1, history.Count - place - 1); history.Add((s.PatchId, want)); place++; }      // an edit after an undo ends what could be redone
            now = want; Same(All(s), now, log[^1]);
            foreach (var k in kept.TakeLast(6)) Same(All(k.Stream), k.Data, $"a slice or snapshot of step {k.Step}");      // later edits do not reach it
        }
        foreach (var k in kept) Assert.That(All(k.Stream), Is.EqualTo(k.Data), $"seed {seed}: a slice or snapshot of step {k.Step}, at the end");
        foreach (var h in history) { Assert.That(s.Restore(h.Id)); Assert.That(All(s), Is.EqualTo(h.Data)); }
    }
}
