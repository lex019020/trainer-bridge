using TrainerBridge.Core.Updates;

namespace TrainerBridge.Tests;

public class UpdateTests
{
    const string Latest = """
    {
      "tag_name": "v0.4.0", "name": "Trainer Bridge 0.4.0", "draft": false, "prerelease": false,
      "html_url": "https://github.com/lex019020/trainer-bridge/releases/tag/v0.4.0",
      "assets": [
        { "name": "notes.txt", "size": 10, "browser_download_url": "https://github.com/x/notes.txt" },
        { "name": "TrainerBridge-0.4.0-win-x64.zip", "size": 50186356,
          "digest": "sha256:E6CF5D441E63C5F41A6BCB3D5AA6B864C553B43DDA94CEAEAD67A0D815B1A28B",
          "browser_download_url": "https://github.com/lex019020/trainer-bridge/releases/download/v0.4.0/TrainerBridge-0.4.0-win-x64.zip" }
      ]
    }
    """;

    [Fact]
    public void TheLatestReleaseAndItsWindowsZipAreRead()
    {
        var r = ReleaseCheck.Parse(Latest)!;
        Assert.Equal(new Version(0, 4, 0), r.Version);
        Assert.Equal("TrainerBridge-0.4.0-win-x64.zip", r.AssetName);
        Assert.EndsWith("/v0.4.0/TrainerBridge-0.4.0-win-x64.zip", r.AssetUrl);
        Assert.Equal(50186356, r.Size);
        Assert.Equal("e6cf5d441e63c5f41a6bcb3d5aa6b864c553b43dda94ceaead67a0d815b1a28b", r.Sha256);
        Assert.True(ReleaseCheck.IsNewer(r, "0.3.0"));
        Assert.True(ReleaseCheck.IsNewer(r, "0.3.9+abc"));
        Assert.False(ReleaseCheck.IsNewer(r, "0.4.0"));
        Assert.False(ReleaseCheck.IsNewer(r, "1.0.0"));
        Assert.False(ReleaseCheck.IsNewer(r, "?"));
    }

    [Theory]
    [InlineData("""{"tag_name":"v0.4.0","draft":true,"assets":[]}""")]
    [InlineData("""{"tag_name":"v0.4.0","prerelease":true,"assets":[{"name":"TrainerBridge-0.4.0-win-x64.zip","browser_download_url":"https://x/y.zip"}]}""")]
    [InlineData("""{"tag_name":"nightly","assets":[{"name":"TrainerBridge-0.4.0-win-x64.zip","browser_download_url":"https://x/y.zip"}]}""")]
    [InlineData("""{"tag_name":"v0.4.0","assets":[{"name":"TrainerBridge-0.4.0-win-x64.zip","browser_download_url":"http://x/y.zip"}]}""")]
    [InlineData("""{"tag_name":"v0.4.0","assets":[{"name":"other.zip","browser_download_url":"https://x/y.zip"}]}""")]
    [InlineData("not json")]
    [InlineData("""{"message":"Not Found"}""")]
    public void AnythingElseIsNoUpdate(string json) => Assert.Null(ReleaseCheck.Parse(json));

    [Theory]
    [InlineData("v0.3.0", 0, 3, 0)]
    [InlineData("0.3.1", 0, 3, 1)]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("0.3.0+0ed0155", 0, 3, 0)]
    public void VersionsAreReadFromTagsAndBuilds(string text, int major, int minor, int build) =>
        Assert.Equal(new Version(major, minor, build), ReleaseCheck.ParseVersion(text));
}
