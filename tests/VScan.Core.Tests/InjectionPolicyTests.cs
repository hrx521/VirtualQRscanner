using System.Text;
using VScan.Core.Gs1;
using VScan.Core.Injection;
using VScan.Core.Models;
using VScan.Core.Udi;

namespace VScan.Core.Tests;

public class InjectionPolicyTests
{
    private const string CompleteUdi = "0106921041411591112304191728041810B23100613\u001D2100226";

    private static ScanResult MakeScan(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var gs1 = Gs1Parser.Default.Parse(bytes);
        var code = new ScanCode
        {
            Symbology = "QRCode",
            Engine = "test",
            Text = text,
            RawBytes = bytes,
            Fnc1FirstPosition = text.StartsWith('\u001D'),
            CapturedAt = DateTimeOffset.Now,
        };

        return new ScanResult
        {
            ScanId = "scan-test",
            Code = code,
            Gs1 = gs1,
            Udi = UdiBuilder.Build(gs1),
            DeviceId = "test",
            ScannedAt = DateTimeOffset.Now,
        };
    }

    [Fact]
    public void CompleteUdi_IsComplete()
    {
        ScanResult scan = MakeScan(CompleteUdi);

        Assert.True(scan.Gs1.IsInjectable);
        Assert.True(scan.Udi.IsComplete);
    }

    [Fact]
    public void DiOnly_IsNotComplete()
    {
        ScanResult scan = MakeScan("0106921041411591");

        Assert.Null(scan.Udi.Lot);
        Assert.False(scan.Udi.IsComplete);
    }

    [Fact]
    public void QuantityOnly_DoesNotCompleteUdi()
    {
        ScanResult scan = MakeScan("01069210414115913012");

        Assert.Equal(12, scan.Udi.Quantity);
        Assert.False(scan.Udi.IsComplete);
    }

    [Fact]
    public void CompleteUdi_IsInjectedRegardlessOfNonUdiSwitch()
    {
        ScanResult scan = MakeScan(CompleteUdi);

        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: false,
            NonUdiTextStrategy.Canonical);

        Assert.True(decision.ShouldInject);
        Assert.False(decision.IsNonUdi);
        Assert.Equal(scan.Gs1.Canonical, decision.Text);
    }

    [Fact]
    public void IncompleteUdi_Disabled_Skips()
    {
        ScanResult scan = MakeScan("0106921041411591");

        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: false,
            NonUdiTextStrategy.Canonical);

        Assert.False(decision.ShouldInject);
        Assert.True(decision.IsNonUdi);
        Assert.Equal("non-udi-disabled", decision.SkipReason);
        Assert.Equal("(01)06921041411591", decision.Text);
    }

    [Fact]
    public void IncompleteUdi_CanonicalStrategy_UsesCanonical()
    {
        ScanResult scan = MakeScan("0106921041411591");

        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: true,
            NonUdiTextStrategy.Canonical);

        Assert.True(decision.ShouldInject);
        Assert.True(decision.IsNonUdi);
        Assert.Equal("(01)06921041411591", decision.Text);
    }

    [Fact]
    public void IncompleteUdi_RawStrategy_UsesDecodedText()
    {
        ScanResult scan = MakeScan("0106921041411591");

        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: true,
            NonUdiTextStrategy.RawText);

        Assert.Equal("0106921041411591", decision.Text);
    }

    [Fact]
    public void PlainText_CanonicalStrategy_FallsBackToDecodedText()
    {
        ScanResult scan = MakeScan("https://example.test/vscan");

        Assert.Equal(string.Empty, scan.Gs1.Canonical);
        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: true,
            NonUdiTextStrategy.Canonical);

        Assert.True(decision.ShouldInject);
        Assert.True(decision.IsNonUdi);
        Assert.Equal("https://example.test/vscan", decision.Text);
    }

    [Fact]
    public void NonUdiText_SanitizesControlsAndGs()
    {
        ScanResult scan = MakeScan("A\u001DB\nC\tD");

        InjectionDecision decision = InjectionPolicy.Decide(
            scan,
            injectNonUdi: true,
            NonUdiTextStrategy.RawText);

        Assert.Equal("AB C D", decision.Text);
        Assert.DoesNotContain('\u001D', decision.Text);
    }

    [Fact]
    public void EmptyOrTooLong_Skips()
    {
        ScanResult empty = MakeScan(string.Empty);
        InjectionDecision emptyDecision = InjectionPolicy.Decide(
            empty,
            injectNonUdi: true,
            NonUdiTextStrategy.Canonical);

        Assert.False(emptyDecision.ShouldInject);
        Assert.Equal("non-udi-empty", emptyDecision.SkipReason);

        ScanResult longText = MakeScan("https://example.test/too-long");
        InjectionDecision longDecision = InjectionPolicy.Decide(
            longText,
            injectNonUdi: true,
            NonUdiTextStrategy.Canonical,
            maxTextLength: 4);

        Assert.False(longDecision.ShouldInject);
        Assert.Equal("non-udi-too-long", longDecision.SkipReason);
    }
}
