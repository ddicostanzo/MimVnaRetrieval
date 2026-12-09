using DocsBuilder;

namespace DocsBuilder.Tests;

/// <summary>The swap must leave the previous output intact when any move fails part-way (review G2a-1).</summary>
public class SwapTests
{
    private static string NewDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "swap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Site(string dir, string marker)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.html"), marker);
    }

    [Fact]
    public void Failed_move_of_the_second_site_restores_the_old_output()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");

            void FailOnNewStaff(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                Directory.Move(from, to);
            }

            Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, FailOnNewStaff));

            Assert.Equal("old-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
            Assert.Equal(new[] { "staff", "user" },
                Directory.GetDirectories(outDir).Select(Path.GetFileName).OrderBy(n => n).ToArray());
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failed_swap_that_cannot_restore_says_where_the_previous_copy_is()
    {
        var temp = NewDir(); var outDir = NewDir();
        FileStream? locked = null;
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            File.WriteAllText(Path.Combine(temp, "user", "other.html"), "new-other");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var userLive = Path.Combine(outDir, "user");
            var staffLive = Path.Combine(outDir, "staff");
            var deleted = new List<string>();

            // The lock is on purpose: it proves that Swap never deletes a placed site in place. Once the new user site
            // is live, index.html in it is held open without FileShare.Delete. If Swap ever called Directory.Delete on
            // that live folder, it would remove other.html and then stop at the locked index.html, leaving a half site,
            // so the assertion that both files are still there would fail. This relies on Windows share semantics
            // (a file opened without FileShare.Delete cannot be deleted), so it holds on net10.0-windows only.
            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                if (from == userLive && to.EndsWith("-new", StringComparison.Ordinal)) throw new IOException("cannot move placed site");
                Directory.Move(from, to);
                if (from == Path.Combine(temp, "user"))
                    locked = new FileStream(Path.Combine(userLive, "index.html"), FileMode.Open, FileAccess.Read, FileShare.Read);
            }

            void Record(string d) { deleted.Add(d); if (Directory.Exists(d)) Directory.Delete(d, true); }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, Record));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains("could not be restored", ex.Message);
            Assert.Contains(userLive + " (left as the new site; the previous copy is at " + userLive + ".old-", ex.Message);

            // The placed first site stays live and whole; the second site is back to old.
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(userLive, "index.html")));
            Assert.Equal("new-other", File.ReadAllText(Path.Combine(userLive, "other.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(staffLive, "index.html")));
            Assert.DoesNotContain(userLive, deleted);
            Assert.DoesNotContain(staffLive, deleted);
        }
        finally { locked?.Dispose(); Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Placed_site_that_cannot_be_moved_aside_is_listed_even_when_it_had_no_previous_copy()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "staff"), "old-staff");
            var userLive = Path.Combine(outDir, "user");

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                if (from == userLive && to.EndsWith("-new", StringComparison.Ordinal)) throw new IOException("cannot move placed site");
                Directory.Move(from, to);
            }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains(userLive + " (left as the new site; there was no previous copy)", ex.Message);
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(userLive, "index.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Guard_restore_scenario_never_deletes_a_live_site_path()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var deleted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                Directory.Move(from, to);
            }

            void Record(string d) { deleted.Add(d); if (Directory.Exists(d)) Directory.Delete(d, true); }

            Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, Record));
            Assert.Equal("old-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Single(deleted);
            Assert.EndsWith("-new", deleted[0]);
            Assert.DoesNotContain(Path.Combine(outDir, "user"), deleted);
            Assert.DoesNotContain(Path.Combine(outDir, "staff"), deleted);
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Guard_success_scenario_deletes_only_parked_old_copies_and_stays_silent_when_that_fails()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var deleted = new List<string>();

            void FailingDelete(string d) { deleted.Add(d); throw new IOException("old copy is busy"); }

            SiteBuilder.Swap(temp, outDir, delete: FailingDelete);

            Assert.Equal(2, deleted.Count);
            Assert.All(deleted, d => Assert.Contains(".old-", d));
            Assert.DoesNotContain(Path.Combine(outDir, "user"), deleted);
            Assert.DoesNotContain(Path.Combine(outDir, "staff"), deleted);
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Equal("new-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failed_discard_delete_is_reported_in_a_plain_IOException_when_the_old_output_is_restored()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var attempted = new List<string>();
            var original = new IOException("simulated lock");

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw original;
                Directory.Move(from, to);
            }

            void FailingDelete(string d) { attempted.Add(d); throw new IOException("busy"); }

            var ex = Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete));
            var discard = Assert.Single(attempted);
            Assert.EndsWith("-new", discard);
            Assert.Equal("simulated lock; the discarded new site could not be deleted: " + discard, ex.Message);
            Assert.Same(original, ex.InnerException);
            Assert.Equal("old-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Several_failed_discard_deletes_are_joined_in_placement_order()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var attempted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new IOException("simulated lock");
                Directory.Move(from, to);
            }

            void FailingDelete(string d) { attempted.Add(d); throw new IOException("busy"); }

            var ex = Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete, sites));
            Assert.Equal(2, attempted.Count);
            Assert.StartsWith(Path.Combine(outDir, "a"), attempted[0]);
            Assert.StartsWith(Path.Combine(outDir, "b"), attempted[1]);
            Assert.Equal("simulated lock; the discarded new site could not be deleted: " + attempted[0] + ", " + attempted[1], ex.Message);
            foreach (var s in sites) Assert.Equal("old-" + s, File.ReadAllText(Path.Combine(outDir, s, "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failed_discard_delete_is_appended_after_the_not_restored_list()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var aLive = Path.Combine(outDir, "a");
            var attempted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new IOException("simulated lock");
                if (to == aLive && from.Contains(".old-", StringComparison.Ordinal) && !from.EndsWith("-new", StringComparison.Ordinal))
                    throw new IOException("cannot restore");
                Directory.Move(from, to);
            }

            void FailingDelete(string d) { attempted.Add(d); throw new IOException("busy"); }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete, sites));
            Assert.IsType<SwapRestoreException>(ex);
            var discard = Assert.Single(attempted);
            Assert.StartsWith(Path.Combine(outDir, "b") + ".old-", discard);
            var suffix = "; the discarded new site could not be deleted: " + discard;
            Assert.EndsWith(suffix, ex.Message);
            Assert.True(ex.Message.IndexOf("could not be restored for", StringComparison.Ordinal) < ex.Message.IndexOf(suffix, StringComparison.Ordinal));
            Assert.Equal("new-a", File.ReadAllText(Path.Combine(aLive, "index.html")));
            Assert.Equal("old-b", File.ReadAllText(Path.Combine(outDir, "b", "index.html")));
            Assert.Equal("old-c", File.ReadAllText(Path.Combine(outDir, "c", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Non_IO_error_moving_a_placed_site_aside_is_listed_and_later_sites_are_still_restored()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var aLive = Path.Combine(outDir, "a");

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new IOException("simulated lock");
                if (from == aLive && to.EndsWith("-new", StringComparison.Ordinal)) throw new InvalidOperationException("odd failure");
                Directory.Move(from, to);
            }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, sites: sites));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains(aLive + " (left as the new site; the previous copy is at " + aLive + ".old-", ex.Message);
            Assert.Equal("new-a", File.ReadAllText(Path.Combine(aLive, "index.html")));
            Assert.Equal("old-b", File.ReadAllText(Path.Combine(outDir, "b", "index.html")));
            Assert.Equal("old-c", File.ReadAllText(Path.Combine(outDir, "c", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Non_IO_error_restoring_an_old_copy_keeps_the_new_site_live_and_later_sites_are_still_restored()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var aLive = Path.Combine(outDir, "a");

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new IOException("simulated lock");
                if (to == aLive && from.Contains(".old-", StringComparison.Ordinal) && !from.EndsWith("-new", StringComparison.Ordinal))
                    throw new InvalidOperationException("odd restore");
                Directory.Move(from, to);
            }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, sites: sites));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains(aLive + " (left as the new site; the previous copy is at " + aLive + ".old-", ex.Message);
            Assert.Contains(": odd restore)", ex.Message);
            Assert.Equal("new-a", File.ReadAllText(Path.Combine(aLive, "index.html")));
            Assert.Equal("old-b", File.ReadAllText(Path.Combine(outDir, "b", "index.html")));
            Assert.Equal("old-c", File.ReadAllText(Path.Combine(outDir, "c", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Non_IO_error_deleting_a_discard_is_reported_and_the_rollback_continues()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var attempted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new IOException("simulated lock");
                Directory.Move(from, to);
            }

            void FailingDelete(string d) { attempted.Add(d); throw new InvalidOperationException("odd delete"); }

            var ex = Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete, sites));
            Assert.Equal(2, attempted.Count);
            Assert.Equal("simulated lock; the discarded new site could not be deleted: " + attempted[0] + ", " + attempted[1], ex.Message);
            foreach (var s in sites) Assert.Equal("old-" + s, File.ReadAllText(Path.Combine(outDir, s, "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Old_copy_is_restored_before_the_discarded_new_site_is_deleted()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var userLive = Path.Combine(outDir, "user");
            var log = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                Directory.Move(from, to);
                log.Add("move " + from + " -> " + to);
            }

            void Record(string d) { log.Add("delete " + d); if (Directory.Exists(d)) Directory.Delete(d, true); }

            Assert.Throws<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, Record));
            var restore = log.FindIndex(e => e.StartsWith("move " + userLive + ".old-", StringComparison.Ordinal)
                && !e.Contains("-new ->", StringComparison.Ordinal) && e.EndsWith(" -> " + userLive, StringComparison.Ordinal));
            var delete = log.FindIndex(e => e.StartsWith("delete " + userLive + ".old-", StringComparison.Ordinal) && e.EndsWith("-new", StringComparison.Ordinal));
            Assert.True(restore >= 0 && delete >= 0, string.Join(Environment.NewLine, log));
            Assert.True(restore < delete, string.Join(Environment.NewLine, log));
            Assert.Equal("old-user", File.ReadAllText(Path.Combine(userLive, "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failed_restore_moves_the_new_site_back_and_deletes_nothing()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var userLive = Path.Combine(outDir, "user");
            var deleted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                if (to == userLive && from.Contains(".old-", StringComparison.Ordinal) && !from.EndsWith("-new", StringComparison.Ordinal))
                    throw new IOException("cannot restore");
                Directory.Move(from, to);
            }

            void Record(string d) { deleted.Add(d); if (Directory.Exists(d)) Directory.Delete(d, true); }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, Record));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains(userLive + " (left as the new site; the previous copy is at " + userLive + ".old-", ex.Message);
            Assert.Contains(": cannot restore)", ex.Message);
            Assert.Empty(deleted);
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(userLive, "index.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failed_restore_and_failed_move_back_name_both_copies()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var userLive = Path.Combine(outDir, "user");
            var deleted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw new IOException("simulated lock");
                if (to == userLive && from.Contains(".old-", StringComparison.Ordinal)) throw new IOException("cannot restore");
                Directory.Move(from, to);
            }

            void Record(string d) { deleted.Add(d); if (Directory.Exists(d)) Directory.Delete(d, true); }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, Record));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains(userLive + " (no live site; the new site is at " + userLive + ".old-", ex.Message);
            Assert.Contains("-new and the previous copy is at " + userLive + ".old-", ex.Message);
            Assert.Empty(deleted);
            Assert.False(Directory.Exists(userLive));
            var parked = Directory.GetDirectories(outDir, "user.old-*");
            Assert.Equal(2, parked.Length);
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(parked.Single(p => p.EndsWith("-new", StringComparison.Ordinal)), "index.html")));
            Assert.Equal("old-user", File.ReadAllText(Path.Combine(parked.Single(p => !p.EndsWith("-new", StringComparison.Ordinal)), "index.html")));
            Assert.Equal("old-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failure_that_is_not_an_IO_error_is_rethrown_as_is_and_leftovers_are_not_reported()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var original = new InvalidOperationException("not an io error");

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "staff")) throw original;
                Directory.Move(from, to);
            }

            void FailingDelete(string d) => throw new IOException("busy");

            var ex = Assert.Throws<InvalidOperationException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete));
            Assert.Same(original, ex);
            Assert.Equal("old-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Failure_that_is_not_an_IO_error_still_throws_the_restore_exception_without_leftovers()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            var sites = new[] { "a", "b", "c" };
            foreach (var s in sites) { Site(Path.Combine(temp, s), "new-" + s); Site(Path.Combine(outDir, s), "old-" + s); }
            var aLive = Path.Combine(outDir, "a");
            var attempted = new List<string>();

            void Fail(string from, string to)
            {
                if (from == Path.Combine(temp, "c")) throw new InvalidOperationException("not an io error");
                if (to == aLive && from.Contains(".old-", StringComparison.Ordinal) && !from.EndsWith("-new", StringComparison.Ordinal))
                    throw new IOException("cannot restore");
                Directory.Move(from, to);
            }

            void FailingDelete(string d) { attempted.Add(d); throw new IOException("busy"); }

            var ex = Assert.ThrowsAny<IOException>(() => SiteBuilder.Swap(temp, outDir, Fail, FailingDelete, sites));
            Assert.IsType<SwapRestoreException>(ex);
            Assert.Contains("could not be restored", ex.Message);
            Assert.Single(attempted);
            Assert.DoesNotContain("could not be deleted", ex.Message);
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Non_IO_error_deleting_a_parked_copy_after_a_successful_swap_is_ignored()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user"); Site(Path.Combine(outDir, "staff"), "old-staff");
            var deleted = new List<string>();

            void FailingDelete(string d) { deleted.Add(d); throw new InvalidOperationException("not an io error"); }

            SiteBuilder.Swap(temp, outDir, delete: FailingDelete);

            Assert.Equal(2, deleted.Count);                         // the first failure does not stop the second delete
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Equal("new-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }

    [Fact]
    public void Build_reports_a_non_IO_swap_failure_as_an_error_and_keeps_the_previous_output()
    {
        using var f = FixtureRepo.Simple();
        Assert.True(f.Build().Success);
        var before = f.Html("user", "index.html");
        var staffTemp = "";

        void Fail(string from, string to)
        {
            if (Path.GetFileName(from) == "staff" && from.Contains(".tmp-", StringComparison.Ordinal))
            {
                staffTemp = from;
                throw new InvalidOperationException("not an io error");
            }
            Directory.Move(from, to);
        }

        var r = f.Build(o => o.Move = Fail);

        Assert.False(r.Success);
        Assert.True(r.PreviousOutputIntact);
        var error = Assert.Single(r.Errors);
        Assert.Contains("could not write the output: not an io error", error.ToString());
        Assert.Equal(before, f.Html("user", "index.html"));
        Assert.NotEqual("", staffTemp);
        Assert.False(Directory.Exists(Path.GetDirectoryName(staffTemp)));   // the temp folder is still cleaned up
    }

    [Fact]
    public void Successful_swap_replaces_both_sites_and_leaves_no_parked_folders()
    {
        var temp = NewDir(); var outDir = NewDir();
        try
        {
            Site(Path.Combine(temp, "user"), "new-user"); Site(Path.Combine(temp, "staff"), "new-staff");
            Site(Path.Combine(outDir, "user"), "old-user");
            SiteBuilder.Swap(temp, outDir);
            Assert.Equal("new-user", File.ReadAllText(Path.Combine(outDir, "user", "index.html")));
            Assert.Equal("new-staff", File.ReadAllText(Path.Combine(outDir, "staff", "index.html")));
            Assert.Equal(2, Directory.GetDirectories(outDir).Length);
        }
        finally { Directory.Delete(temp, true); Directory.Delete(outDir, true); }
    }
}
