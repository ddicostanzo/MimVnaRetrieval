namespace MimVnaRetrieval.Tests;

/// <summary>
/// Selection decisions taken 2026-12-04: a blank Patient ID is not a match, MRN letter case is ignored, and a series
/// without a Study Instance UID sends the request to review. All identifiers are synthetic.
/// </summary>
public sealed class SelectionDecisionTests
{
    private static readonly DateTime Ref = new(2016, 2, 18);

    private static RequestRecord Request(string mrn = "TEST0001") => new()
    {
        RequestPk = 1, JobId = 1, RequestId = "r1", Mrn = mrn,
        ReferenceDate = Ref, WindowStart = Ref.AddDays(-15), WindowEnd = Ref.AddDays(15),
    };

    private static JobRecord Job(string rule) => new() { JobId = 1, SelectionRule = rule };

    private static SeriesRecord Series(string uid, string? studyUid, DateTime date, string? patientId = "TEST0001") => new()
    {
        TransferId = 1, SeriesInstanceUid = uid, StudyInstanceUid = studyUid, StudyDate = date, PatientId = patientId,
    };

    // 1a -----------------------------------------------------------------------------------------------

    [Fact]
    public void A_blank_patient_id_sends_the_request_to_review_and_copies_nothing()
    {
        var outcome = SelectionEngine.Select(Request(), Job(SelectionRules.AllMatches), new[]
        {
            Series("1.1", "9.1", Ref),
            Series("1.2", "9.1", Ref, patientId: "  "),
        });

        Assert.Equal(RequestStatus.Review, outcome.Status);
        Assert.DoesNotContain(outcome.Decisions, d => d.Selected);
        Assert.Contains(outcome.Decisions, d => d.Series.SeriesInstanceUid == "1.2" && d.Reason == "MISSING_PATIENT_ID");
        Assert.Contains(outcome.Decisions, d => d.Series.SeriesInstanceUid == "1.1" && d.Reason == "HELD_PATIENT_ID_MISMATCH");
    }

    [Fact]
    public void A_null_patient_id_is_treated_the_same_as_blank()
    {
        var outcome = SelectionEngine.Select(Request(), Job(SelectionRules.AllMatches), new[] { Series("1.1", "9.1", Ref, patientId: null) });

        Assert.Equal(RequestStatus.Review, outcome.Status);
        Assert.Equal("MISSING_PATIENT_ID", Assert.Single(outcome.Decisions).Reason);
    }

    // 1b -----------------------------------------------------------------------------------------------

    [Fact]
    public void Patient_id_matching_ignores_letter_case()
    {
        var outcome = SelectionEngine.Select(Request("ab1234"), Job(SelectionRules.AllMatches), new[] { Series("1.1", "9.1", Ref, patientId: "AB1234") });

        Assert.Equal(RequestStatus.Copying, outcome.Status);
    }

    [Fact]
    public void Rows_whose_mrn_differs_only_in_case_are_planned_as_one_patient()
    {
        var job = new JobDefinition { WindowDays = 15, Modalities = { "MR" } };
        job.Rows.Add(new JobRow(1, "r1", "AB1234", Ref, null, null));
        job.Rows.Add(new JobRow(2, "r2", "ab1234", Ref.AddDays(2), null, null));

        var plan = WindowPlanner.Plan(job, maxMergedDays: 120);

        var retrieval = Assert.Single(plan);
        Assert.Equal(new[] { "r1", "r2" }, retrieval.RequestIds);
    }

    // 1c -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(SelectionRules.AllMatches)]
    [InlineData(SelectionRules.ClosestStudy)]
    [InlineData(SelectionRules.ReviewIfMultiple)]
    public void A_series_without_a_study_uid_sends_the_request_to_review(string rule)
    {
        var outcome = SelectionEngine.Select(Request(), Job(rule), new[]
        {
            Series("1.1", null, Ref),
            Series("1.2", null, Ref),
            Series("1.3", "9.3", Ref.AddDays(5)),
        });

        Assert.Equal(RequestStatus.Review, outcome.Status);
        Assert.DoesNotContain(outcome.Decisions, d => d.Selected);
        Assert.All(outcome.Decisions, d => Assert.Equal("REVIEW_NO_STUDY_UID", d.Reason));
    }

    [Fact]
    public void An_excluded_series_without_a_study_uid_does_not_force_review()
    {
        var job = Job(SelectionRules.ClosestStudy);
        job.ExcludeSeries = "localizer";
        var noUid = Series("1.1", null, Ref);
        noUid.SeriesDescription = "3 plane localizer";

        var outcome = SelectionEngine.Select(Request(), job, new[] { noUid, Series("1.2", "9.2", Ref) });

        Assert.Equal(RequestStatus.Copying, outcome.Status);
    }
}
