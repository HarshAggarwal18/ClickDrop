using System.Text;
using ClickDrop.Core.Files;
using ClickDrop.Core.Security;
using Xunit;

namespace ClickDrop.Core.Tests;

public class FileNameTests
{
    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData("../../Windows/System32/evil.dll", "evil.dll")]
    [InlineData("..\\..\\boot.ini", "boot.ini")]
    [InlineData("invoice\u202Egpj.exe", "invoicegpj.exe")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("a<b>c:d\"e|f?g*h", "a_b_c_d_e_f_g_h")]
    [InlineData("name.txt:Zone.Identifier", "name.txt_Zone.Identifier")]
    [InlineData("trailing. . .", "trailing")]
    [InlineData(".hidden", "_hidden")]
    [InlineData("", "file")]
    [InlineData("..", "file")]
    [InlineData("tab\tname.txt", "tabname.txt")]
    public void Sanitizes(string input, string expected) => Assert.Equal(expected, FileNames.Sanitize(input));

    [Fact]
    public void LongNamesKeepTheirExtension()
    {
        string name = new string('a', 400) + ".mp4";
        string clean = FileNames.Sanitize(name);
        Assert.True(clean.Length <= 180);
        Assert.EndsWith(".mp4", clean);
    }

    [Fact]
    public void NumbersDuplicates()
    {
        Assert.Equal("photo (1).jpg", FileNames.Numbered("photo.jpg", 1));
        Assert.Equal("README (2)", FileNames.Numbered("README", 2));
    }
}

public class FileTypeTests
{
    private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1 };
    private static readonly byte[] Pe = Encoding.ASCII.GetBytes("MZ\x90\0\x03\0\0\0\x04\0\0\0\xFF\xFF");
    private static readonly byte[] Zip = { (byte)'P', (byte)'K', 3, 4, 20, 0, 0, 0, 8, 0, 0, 0, 0, 0 };
    private static readonly byte[] EncryptedZip = { (byte)'P', (byte)'K', 3, 4, 20, 0, 1, 0, 8, 0, 0, 0, 0, 0 };

    [Fact]
    public void PhotosPassThrough()
    {
        FileVerdict v = FileTypes.ClassifyForWindows("IMG_0001.jpg", Jpeg);
        Assert.False(v.Hold);
        Assert.Equal(FileCategory.Image, v.Category);
    }

    [Fact]
    public void ProgramsAreHeld() => Assert.True(FileTypes.ClassifyForWindows("setup.exe", Pe).Hold);

    [Fact]
    public void ProgramRenamedAsPhotoIsHeld()
    {
        FileVerdict v = FileTypes.ClassifyForWindows("holiday.jpg", Pe);
        Assert.True(v.Hold);
        Assert.Equal(FileCategory.Program, v.Category);
    }

    [Fact]
    public void ScriptsAreHeld() => Assert.True(FileTypes.ClassifyForWindows("run.ps1", Encoding.ASCII.GetBytes("Write-Host 'hi'")).Hold);

    [Fact]
    public void ArchivesAreHeld() => Assert.True(FileTypes.ClassifyForWindows("notes.zip", Zip).Hold);

    [Fact]
    public void EncryptedArchivesSaySo()
    {
        FileVerdict v = FileTypes.ClassifyForWindows("secret.zip", EncryptedZip);
        Assert.True(v.Hold);
        Assert.Contains("Encrypted", v.HoldReason);
    }

    [Fact]
    public void OfficeDocumentsPassThrough() => Assert.False(FileTypes.ClassifyForWindows("report.docx", Zip).Hold);

    [Fact]
    public void MismatchIsHeld() => Assert.True(FileTypes.ClassifyForWindows("photo.png", Jpeg).Hold);

    [Fact]
    public void EmptyFilesAreFine() => Assert.False(FileTypes.ClassifyForWindows("empty.jpg", []).Hold);

    [Theory]
    [InlineData("app.apk", true)]
    [InlineData("bundle.XAPK", true)]
    [InlineData("photo.jpg", false)]
    public void AndroidInstallers(string name, bool blocked) => Assert.Equal(blocked, FileTypes.IsAndroidInstaller(name));
}

public class PairingTests
{
    [Fact]
    public void InviteRoundTrips()
    {
        var invite = new PairingInvite(new[] { "192.168.1.20", "10.0.0.5" }, 47823, new string('a', 64), PairingCode.NewToken(), "OMEN & Co");
        PairingInvite? parsed = PairingInvite.TryParse(invite.ToUri());
        Assert.NotNull(parsed);
        Assert.Equal(invite.Hosts, parsed!.Hosts);
        Assert.Equal(invite.Token, parsed.Token);
        Assert.Equal("OMEN & Co", parsed.Name);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("clickdrop://pair?v=2&h=1.2.3.4&p=1&k=00&t=abc")]
    [InlineData("clickdrop://pair?v=1&h=1.2.3.4&p=99999&k=0000000000000000000000000000000000000000000000000000000000000000&t=AAAAAAAAAAAAAAAAAAAAAA")]
    public void RejectsBadInvites(string text) => Assert.Null(PairingInvite.TryParse(text));

    [Fact]
    public void CodeIsStableAndSixDigits()
    {
        string a = PairingCode.Compute(new string('1', 64), new string('2', 64), "token-token-token");
        string b = PairingCode.Compute(new string('1', 64), new string('2', 64), "token-token-token");
        string c = PairingCode.Compute(new string('1', 64), new string('3', 64), "token-token-token");
        Assert.Equal(a, b);
        Assert.Equal(6, a.Length);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void KnownCodeVector()
    {
        // Same vector is checked by the Kotlin tests, so both apps always show the same digits.
        Assert.Equal("076916", PairingCode.Compute(new string('a', 64), new string('b', 64), "AAAAAAAAAAAAAAAAAAAAAA"));
    }
}
