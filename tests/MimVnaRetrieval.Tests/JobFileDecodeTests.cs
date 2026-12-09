using System.Text;

namespace MimVnaRetrieval.Tests;

/// <summary>M-g / L5 / L4: the service and the CLI decode job files the same strict way.</summary>
public sealed class JobFileDecodeTests
{
    private const string Text = "#!MIMJOB v1\nrequest_id,mrn,reference_date\n";

    [Fact]
    public void Utf8_with_or_without_bom_decodes()
    {
        Assert.Equal(Text, JobFileParser.Decode(Encoding.UTF8.GetBytes(Text), out var e1));
        Assert.Null(e1);
        Assert.Equal(Text, JobFileParser.Decode(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Text)).ToArray(), out var e2));
        Assert.Null(e2);
    }

    [Fact]
    public void Utf16_is_refused_with_save_as_utf8_advice()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(Text)).ToArray();

        Assert.Null(JobFileParser.Decode(bytes, out var error));
        Assert.Contains("UTF-8", error);
    }

    [Fact]
    public void Ansi_text_with_accents_is_refused_instead_of_silently_mangled()
    {
        var bytes = Encoding.Latin1.GetBytes(Text + "r1,TEST0001,2020-01-01,Crâne\n");

        Assert.Null(JobFileParser.Decode(bytes, out var error));
        Assert.Contains("UTF-8", error);
    }

    [Fact]
    public void An_oversized_file_is_refused()
    {
        Assert.Null(JobFileParser.Decode(new byte[JobFileParser.MaxFileBytes + 1], out var error));
        Assert.Contains("MB", error);
    }
}
