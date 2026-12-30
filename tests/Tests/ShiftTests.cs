using System.Text;
using System.Text.Json;
using FeatureShift;

namespace Tests;

public sealed class ShiftTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "feature-shift-" + Guid.NewGuid().ToString("N"));
    public ShiftTests() => Directory.CreateDirectory(root);
    private string Data(params string[] rows) { var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".jsonl"); File.WriteAllText(path, string.Join('\n', rows) + "\n", new UTF8Encoding(false)); return path; }
    private static string Row(string id, double x, double c = 7) => JsonSerializer.Serialize(new { id, features = new { x, constant = c }, metadata = new { text = "private-body" } });
    private string Reference() => Data(Row("id-1", 1), Row("id-2", 3));
    private string Candidate() => Data(Row("id-2", 3), Row("id-3", 5));
    private static (int Code, string Output, string Error) Run(params string[] args) { using var output = new StringWriter(); using var error = new StringWriter(); var code = App.Run(args, output, error); return (code, output.ToString(), error.ToString()); }

    [Theory]
    [InlineData("1e-400")]
    [InlineData("-1e-999")]
    [InlineData("0.0001e-400")]
    public void NumberUnderflowInJsonIsRejected(string number)
    {
        var invalid = Data("{\"id\":\"a\",\"features\":{\"x\":" + number + "}}");
        var valid = Data("""{"id":"b","features":{"x":1}}""");
        foreach (var result in new[]
        {
            Run("--reference", invalid, "--candidate", valid),
            Run("--reference", valid, "--candidate", invalid)
        })
        {
            Assert.Equal(2, result.Code);
            Assert.Empty(result.Output);
            Assert.NotEmpty(result.Error);
        }
    }

    [Theory]
    [InlineData("1e-400")]
    [InlineData("-1e-999")]
    public void NumberUnderflowInGateThresholdIsRejected(string threshold)
    {
        var result = Run("--reference", Reference(), "--candidate", Candidate(), "--max-abs-standardized-mean-difference", threshold);
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Output);
        Assert.NotEmpty(result.Error);
    }

    [Fact]
    public void NumberUnderflowDoesNotRejectLiteralZero()
    {
        var data = Data("""{"id":"a","features":{"x":0e-999}}""", """{"id":"b","features":{"x":-0.00e+999}}""", """{"id":"c","features":{"x":1}}""");
        Assert.Equal(0, Run("--reference", data, "--candidate", data, "--max-abs-standardized-mean-difference", "-0e-999").Code);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1e-200)]
    public void PopulationDeviationTracksChangingScaleInBothInputs(double unit)
    {
        var reference = Data(Row("r1", 0), Row("r2", unit), Row("r3", 5 * unit), Row("r4", 2 * unit));
        var candidate = Data(Row("c1", 5 * unit), Row("c2", 0), Row("c3", 2 * unit), Row("c4", unit));

        var x = Assert.Single(App.Compare(reference, candidate).Features, f => f.Name == "x");
        // Both samples have mean 2 and squared deviations 4 + 1 + 9 + 0 in units of unit².
        Assert.Equal(Math.Sqrt(3.5), x.Reference.PopulationStdDev / unit, 12);
        Assert.Equal(Math.Sqrt(3.5), x.Candidate.PopulationStdDev / unit, 12);
        Assert.Equal(0, x.ReferenceStandardizedMeanDifference!.Value, 12);
    }

    [Fact]
    public void TinyNonconstantReferenceRetainsItsScale()
    {
        var reference = Data("""{"id":"a","features":{"x":1e-200}}""", """{"id":"b","features":{"x":3e-200}}""");
        var candidate = Data("""{"id":"c","features":{"x":4e-200}}""");
        var report = App.Compare(reference, candidate);
        var feature = Assert.Single(report.Features);
        Assert.InRange(feature.Reference.PopulationStdDev / 1e-200, 0.999999999999, 1.000000000001);
        Assert.NotNull(feature.ReferenceStandardizedMeanDifference);
        Assert.InRange(feature.ReferenceStandardizedMeanDifference.Value, 1.999999999999, 2.000000000001);
        Assert.Equal(0, Run("--reference", reference, "--candidate", candidate, "--max-abs-standardized-mean-difference", "2.5").Code);
        Assert.Equal(1, Run("--reference", reference, "--candidate", candidate, "--max-abs-standardized-mean-difference", "1.5").Code);
    }

    [Fact]
    public void GateUsesStrictAbsoluteThresholdAndKeepsReportAndInputs()
    {
        var a = Data("{\"id\":\"a\",\"features\":{\"x\":1}}", "{\"id\":\"b\",\"features\":{\"x\":3}}");
        var b = Data("{\"id\":\"c\",\"features\":{\"x\":-1}}", "{\"id\":\"d\",\"features\":{\"x\":1}}");
        var originalA = File.ReadAllBytes(a); var originalB = File.ReadAllBytes(b);
        var equal = Run("--reference", a, "--candidate", b, "--max-abs-standardized-mean-difference", "2");
        var exceeded = Run("--reference", a, "--candidate", b, "--max-abs-standardized-mean-difference", "1.99");
        Assert.Equal(0, equal.Code); Assert.Equal(1, exceeded.Code); Assert.Equal(equal.Output, exceeded.Output);
        Assert.Empty(exceeded.Error); using var json = JsonDocument.Parse(exceeded.Output);
        Assert.Equal(-2, json.RootElement.GetProperty("features")[0].GetProperty("referenceStandardizedMeanDifference").GetDouble());
        Assert.Equal(originalA, File.ReadAllBytes(a)); Assert.Equal(originalB, File.ReadAllBytes(b));
    }

    [Fact]
    public void UndefinedReferenceScaleFailsOnlyWhenGateIsRequested()
    {
        var a = Reference(); var b = Candidate();
        Assert.Equal(0, Run("--reference", a, "--candidate", b).Code);
        var gated = Run("--reference", a, "--candidate", b, "--max-abs-standardized-mean-difference", "100");
        Assert.Equal(1, gated.Code); using var json = JsonDocument.Parse(gated.Output);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("features")[0].GetProperty("referenceStandardizedMeanDifference").ValueKind);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e999")]
    [InlineData("1,2")]
    public void InvalidGateThresholdProducesNoReport(string threshold)
    {
        var result = Run("--reference", Reference(), "--candidate", Candidate(), "--max-abs-standardized-mean-difference", threshold);
        Assert.Equal(2, result.Code); Assert.Empty(result.Output); Assert.NotEmpty(result.Error);
    }

    [Fact]
    public void HandComputedStatisticsAndOverlapPreserveInputs()
    {
        var reference = Reference(); var candidate = Candidate(); var a = File.ReadAllBytes(reference); var b = File.ReadAllBytes(candidate);
        var report = App.Compare(reference, candidate);
        Assert.Equal(2, report.ReferenceRows); Assert.Equal(2, report.CandidateRows); Assert.Equal(1, report.OverlappingIds);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(a)).ToLowerInvariant(), report.ReferenceSha256);
        var x = Assert.Single(report.Features, f => f.Name == "x");
        Assert.Equal(2, x.Reference.Mean, 12); Assert.Equal(1, x.Reference.PopulationStdDev, 12);
        Assert.Equal(4, x.Candidate.Mean, 12); Assert.Equal(1, x.Candidate.PopulationStdDev, 12);
        Assert.Equal(2, x.MeanDifference, 12); Assert.Equal(2, x.ReferenceStandardizedMeanDifference!.Value, 12);
        Assert.Equal(0, x.CandidateBelowReferenceMin); Assert.Equal(1, x.CandidateAboveReferenceMax);
        var constant = Assert.Single(report.Features, f => f.Name == "constant");
        Assert.Equal(0, constant.Reference.PopulationStdDev); Assert.Null(constant.ReferenceStandardizedMeanDifference);
        Assert.Equal(a, File.ReadAllBytes(reference)); Assert.Equal(b, File.ReadAllBytes(candidate));
    }

    [Fact]
    public void CliOutputsNoIdsOrRawMetadataAndCreatesNoFiles()
    {
        var a = Reference(); var b = Candidate(); var files = Directory.GetFileSystemEntries(root).Order().ToArray();
        var result = Run("--reference", a, "--candidate", b);
        Assert.Equal(0, result.Code); Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output); Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.DoesNotContain("id-1", result.Output); Assert.DoesNotContain("private-body", result.Output); Assert.DoesNotContain(Path.GetFileName(a), result.Output);
        Assert.Equal(files, Directory.GetFileSystemEntries(root).Order().ToArray());
    }

    [Fact]
    public void BoundaryValuesEqualToReferenceRangeAreNotCountedOutside()
    {
        var report = App.Compare(Reference(), Data(Row("a", 1), Row("b", 3), Row("c", 0), Row("d", 4)));
        var x = Assert.Single(report.Features, f => f.Name == "x"); Assert.Equal(1, x.CandidateBelowReferenceMin); Assert.Equal(1, x.CandidateAboveReferenceMax);
    }

    [Fact]
    public void ExactNamesIgnoreObjectOrderButNotCase()
    {
        var reference = Reference();
        var reordered = Data("{\"id\":\"a\",\"features\":{\"constant\":7,\"x\":2}}");
        Assert.Equal(1, App.Compare(reference, reordered).CandidateRows);
        var mismatch = Data("{\"id\":\"a\",\"features\":{\"constant\":7,\"X\":2}}");
        var result = Run("--reference", reference, "--candidate", mismatch);
        Assert.Equal(2, result.Code); Assert.Empty(result.Output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"id\":\"a\",\"features\":{}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":null}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":\"1\"}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":1e999}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":1000000000001}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":1,\"x\":2}}")]
    [InlineData("{\"id\":\"a\",\"features\":{\"x\":1},\"meta\":{\"a\":1,\"a\":2}}")]
    [InlineData("{\"id\":\"\\ud800\",\"features\":{\"x\":1}}")]
    [InlineData("[1]")]
    public void InvalidRowsProduceNoPartialReport(string row)
    {
        var result = Run("--reference", Data(row), "--candidate", Candidate());
        Assert.Equal(2, result.Code); Assert.Empty(result.Output); Assert.NotEmpty(result.Error);
    }

    [Fact]
    public void DuplicateIdsAreRejectedWithinEachDataset()
    {
        var repeated = Data(Row("same", 1), Row("same", 2));
        Assert.Equal(2, Run("--reference", Reference(), "--candidate", repeated).Code);
        Assert.Equal(2, Run("--reference", repeated, "--candidate", Candidate()).Code);
    }

    [Fact]
    public void Utf8BomHashAndBoundsAreExplicit()
    {
        var reference = Reference(); var bytes = File.ReadAllBytes(reference); File.WriteAllBytes(reference, [0xef, 0xbb, 0xbf, .. bytes]);
        var report = App.Compare(reference, Candidate());
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(reference))).ToLowerInvariant(), report.ReferenceSha256);
        var invalid = Data(); File.WriteAllBytes(invalid, [0xff]); Assert.Equal(2, Run("--reference", invalid, "--candidate", Candidate()).Code);
        using (var stream = new FileStream(invalid, FileMode.Create)) stream.SetLength(32L * 1024 * 1024 + 1);
        Assert.Equal(2, Run("--reference", invalid, "--candidate", Candidate()).Code);
    }

    [Fact]
    public void SameDatasetHasZeroShiftAndFullOverlap()
    {
        var input = Reference(); var report = App.Compare(input, input);
        Assert.Equal(2, report.OverlappingIds); Assert.All(report.Features, f => Assert.Equal(0, f.MeanDifference));
    }

    [Theory]
    [InlineData("")]
    [InlineData("--reference")]
    [InlineData("--unknown a")]
    [InlineData("--reference a --reference b")]
    public void InvalidOptionsReturnTwo(string arguments)
    {
        var result = Run(arguments.Length == 0 ? [] : arguments.Split(' ')); Assert.Equal(2, result.Code); Assert.Empty(result.Output);
    }
    public void Dispose() => Directory.Delete(root, true);
}
