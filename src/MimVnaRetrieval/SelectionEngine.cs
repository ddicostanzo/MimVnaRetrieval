namespace MimVnaRetrieval;

/// <summary>The verdict on one retrieved series: whether it is copied, and the reason code that explains it (shown in series.csv).</summary>
/// <param name="Series">The retrieved series the decision is about.</param>
/// <param name="Selected">True when the series will be copied to the destination (only for reason SELECTED).</param>
/// <param name="Reason">Reason code: NO_STUDY_DATE (no Study Date, cannot be placed in a window), MISSING_PATIENT_ID (blank Patient ID),
/// PATIENT_ID_MISMATCH (Patient ID differs from the MRN, case ignored), EXCLUDED_SERIES_DESCRIPTION (description contains an --exclude-series term),
/// STUDY_DESCRIPTION_FILTER (study description lacks study_description_contains), HELD_PATIENT_ID_MISMATCH (otherwise eligible, held because another
/// series failed the identity check), REVIEW_NO_STUDY_UID (held because an eligible series has no Study Instance UID), REVIEW_MULTIPLE_STUDIES
/// (more than one study and the rule is REVIEW_IF_MULTIPLE), NOT_CLOSEST_STUDY (an eligible study that was not chosen), SELECTED.</param>
public sealed record SeriesDecision(SeriesRecord Series, bool Selected, string Reason);

/// <summary>The result of selection for one request: the status it moves to, a message for the submitter, and a decision per series.</summary>
/// <param name="Status">The new request status: COPYING (at least one series selected), NO_MATCH (no eligible study) or REVIEW_REQUIRED (needs a person); see <see cref="RequestStatus"/>.</param>
/// <param name="Message">Explanation stored on the request and shown in the results; null is allowed but the engine always sets one.</param>
/// <param name="MatchedStudies">Number of distinct eligible studies: all eligible studies, not only the chosen ones. 0 for NO_MATCH. For the two identity or Study UID reviews it counts distinct Study Instance UIDs among eligible series (a blank UID counts as one group).</param>
/// <param name="Decisions">One decision per distinct series that lacks a Study Date or is dated inside the request's window. Series outside the window are not listed. Held, filtered and not-chosen series appear with Selected false.</param>
public sealed record SelectionOutcome(string Status, string? Message, int MatchedStudies, IReadOnlyList<SeriesDecision> Decisions);

/// <summary>
/// Decides which retrieved series belong to a request and are copied to the destination.
/// Retrievals may cover a merged (wider) window, so each request only considers series whose
/// Study Date falls inside its own reference_date ± window-days. Pure logic: no I/O, so the same inputs always give the same outcome.
/// Series are matched to the request by Patient ID (letter case ignored) and are held for review rather than guessed at when identity is unclear.
/// </summary>
public static class SelectionEngine
{
    /// <summary>
    /// Chooses the series to copy for one request. Duplicate series UIDs are counted once. Per series, in order: no Study Date gives
    /// NO_STUDY_DATE (kept in the list, never a review); a date outside the request's window (whole days, inclusive) is ignored and
    /// gets no decision; a blank Patient ID gives MISSING_PATIENT_ID and a Patient ID (trimmed, letter case ignored) that differs
    /// from the MRN gives PATIENT_ID_MISMATCH; a series description containing an --exclude-series term (case ignored) gives
    /// EXCLUDED_SERIES_DESCRIPTION; a study description lacking study_description_contains (case ignored) gives STUDY_DESCRIPTION_FILTER.
    /// The rest are eligible. Then: any missing or mismatching Patient ID sends the request to REVIEW_REQUIRED and every eligible
    /// series is HELD_PATIENT_ID_MISMATCH; any eligible series without a Study Instance UID gives REVIEW_REQUIRED with REVIEW_NO_STUDY_UID
    /// (nothing is copied in either case). Eligible series are grouped into studies (study date is its earliest series date)
    /// and ordered by closeness of that date to the reference date in whole days, then on or before the reference date first,
    /// then earliest StudyDateTime text, then Study UID. No studies gives NO_MATCH. Rule REVIEW_IF_MULTIPLE with more than one
    /// study gives REVIEW_REQUIRED and REVIEW_MULTIPLE_STUDIES. Otherwise ALL_MATCHES selects every study and the others
    /// select only the first (closest); chosen series are SELECTED and the rest NOT_CLOSEST_STUDY, giving COPYING.
    /// </summary>
    /// <param name="req">The request: its MRN, reference date, window, and optional study description filter.</param>
    /// <param name="job">The owning job: its exclude-series terms (semicolon separated) and selection rule.</param>
    /// <param name="retrieved">Series retrieved for the request, possibly from a wider merged window and including other requests' series.</param>
    /// <returns>The outcome, with a decision for each series that has a Study Date inside the window or no Study Date. Never null; does not throw for bad data.</returns>
    public static SelectionOutcome Select(RequestRecord req, JobRecord job, IReadOnlyList<SeriesRecord> retrieved)
    {
        var excludes = (job.ExcludeSeries ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var decisions = new List<SeriesDecision>();
        var eligible = new List<SeriesRecord>();
        bool identityMismatch = false;

        foreach (var s in retrieved.GroupBy(x => x.SeriesInstanceUid, StringComparer.Ordinal).Select(g => g.First()))
        {
            if (s.StudyDate is null)
            {
                decisions.Add(new(s, false, "NO_STUDY_DATE"));
                continue;
            }
            if (s.StudyDate.Value.Date < req.WindowStart.Date || s.StudyDate.Value.Date > req.WindowEnd.Date)
                continue; // belongs to another request's part of a merged retrieval

            // Identity: the Patient ID must be present and equal the MRN (letter case ignored). A missing Patient ID
            // can't be confirmed as this patient, so it is handled like a mismatch (decision 2026-12-04).
            if (string.IsNullOrWhiteSpace(s.PatientId))
            {
                identityMismatch = true;
                decisions.Add(new(s, false, "MISSING_PATIENT_ID"));
                continue;
            }
            if (!string.Equals(s.PatientId.Trim(), req.Mrn, StringComparison.OrdinalIgnoreCase))
            {
                identityMismatch = true;
                decisions.Add(new(s, false, "PATIENT_ID_MISMATCH"));
                continue;
            }
            if (excludes.Any(e => (s.SeriesDescription ?? "").Contains(e, StringComparison.OrdinalIgnoreCase)))
            {
                decisions.Add(new(s, false, "EXCLUDED_SERIES_DESCRIPTION"));
                continue;
            }
            if (!string.IsNullOrWhiteSpace(req.StudyDescriptionContains) &&
                !(s.StudyDescription ?? "").Contains(req.StudyDescriptionContains, StringComparison.OrdinalIgnoreCase))
            {
                decisions.Add(new(s, false, "STUDY_DESCRIPTION_FILTER"));
                continue;
            }
            eligible.Add(s);
        }

        if (identityMismatch)
        {
            decisions.AddRange(eligible.Select(s => new SeriesDecision(s, false, "HELD_PATIENT_ID_MISMATCH")));
            return new(RequestStatus.Review, "MIM returned series with a missing Patient ID or one that differs from the requested MRN; nothing was copied.",
                CountStudies(eligible), decisions);
        }

        // Series without a Study Instance UID can't be told apart by study, so the study count and the closest-study
        // choice would be guesses. Send the request to review instead (decision 2026-12-04).
        if (eligible.Any(s => string.IsNullOrWhiteSpace(s.StudyInstanceUid)))
        {
            decisions.AddRange(eligible.Select(s => new SeriesDecision(s, false, "REVIEW_NO_STUDY_UID")));
            return new(RequestStatus.Review,
                "MIM returned series without a Study Instance UID, so studies can't be told apart; nothing was copied. Check the series in MIM.",
                CountStudies(eligible), decisions);
        }

        var studies = eligible
            .GroupBy(s => s.StudyInstanceUid!, StringComparer.Ordinal)
            .Select(g => new
            {
                Uid = g.Key,
                Date = g.Min(x => x.StudyDate!.Value.Date),
                Time = g.Select(x => x.StudyDateTime ?? "").DefaultIfEmpty("").Min(StringComparer.Ordinal) ?? "",
                Series = g.ToList()
            })
            .OrderBy(st => Math.Abs((st.Date - req.ReferenceDate.Date).TotalDays))
            .ThenBy(st => st.Date <= req.ReferenceDate.Date ? 0 : 1)   // tie: prefer on/before the reference date
            .ThenBy(st => st.Time, StringComparer.Ordinal)
            .ThenBy(st => st.Uid, StringComparer.Ordinal)
            .ToList();

        if (studies.Count == 0)
            return new(RequestStatus.NoMatch, "No eligible series in the window after filters.", 0, decisions);

        if (job.SelectionRule == SelectionRules.ReviewIfMultiple && studies.Count > 1)
        {
            foreach (var st in studies)
                decisions.AddRange(st.Series.Select(s => new SeriesDecision(s, false, "REVIEW_MULTIPLE_STUDIES")));
            return new(RequestStatus.Review,
                $"{studies.Count} studies in the window; choose one and resubmit with study_description_contains or --selection=CLOSEST_STUDY.",
                studies.Count, decisions);
        }

        var chosen = job.SelectionRule == SelectionRules.AllMatches ? studies : studies.Take(1).ToList();
        var chosenUids = chosen.Select(c => c.Uid).ToHashSet(StringComparer.Ordinal);

        foreach (var st in studies)
        {
            bool sel = chosenUids.Contains(st.Uid);
            decisions.AddRange(st.Series.Select(s => new SeriesDecision(s, sel, sel ? "SELECTED" : "NOT_CLOSEST_STUDY")));
        }

        int selectedSeries = decisions.Count(d => d.Selected);
        return new(RequestStatus.Copying, $"{chosen.Count} of {studies.Count} studies selected ({selectedSeries} series).",
            studies.Count, decisions);
    }

    private static int CountStudies(IEnumerable<SeriesRecord> s) =>
        s.Select(x => x.StudyInstanceUid ?? "").Distinct(StringComparer.Ordinal).Count();
}
