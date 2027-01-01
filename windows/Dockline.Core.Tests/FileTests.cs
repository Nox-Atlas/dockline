using System.Text.Json.Nodes;
using Dockline.Core;
using Xunit;

public class FileTests
{
    private static string Temp() => Directory.CreateTempSubdirectory("dockline").FullName;

    // The two ends wired to each other, as through the link.
    private static (FileOutbox, FileInbox) Pair(string folder)
    {
        FileOutbox? outbox = null;
        var inbox = new FileInbox(folder, reply => outbox!.Handle(JsonNode.Parse(reply.ToJsonString())!.AsObject()));
        outbox = new FileOutbox(message =>
        {
            inbox.Handle(JsonNode.Parse(message.ToJsonString())!.AsObject());
            return Task.FromResult(true);
        });
        return (outbox, inbox);
    }

    [Fact]
    public async Task AFileArrivesWholeAndNeverReplacesAnother()
    {
        var folder = Temp();
        var (outbox, inbox) = Pair(folder);
        var saved = new List<string>();
        inbox.Saved += saved.Add;
        var data = new byte[1_000_000];
        new Random(1).NextBytes(data);

        Assert.True(await outbox.SendAsync(new MemoryStream(data), "photo.jpg", data.Length));
        Assert.True(await outbox.SendAsync(new MemoryStream(data), "photo.jpg", data.Length));

        Assert.Equal(["photo.jpg", "photo (2).jpg"], saved.Select(p => Path.GetFileName(p)));
        Assert.All(saved, p => Assert.Equal(data, File.ReadAllBytes(p)));
    }

    [Theory]
    [InlineData("..\\..\\evil.exe", "evil.exe")]
    [InlineData("/etc/passwd", "passwd")]
    [InlineData("a<b>:c?.txt", "a_b__c_.txt")]
    [InlineData("..", "fichier")]
    [InlineData("CON.txt", "_CON.txt")]
    public void NamesStayInsideTheFolder(string sent, string kept) => Assert.Equal(kept, FileInbox.SafeName(sent));

    [Fact]
    public void AnInterruptedFileLeavesNothing()
    {
        var folder = Temp();
        var inbox = new FileInbox(folder, _ => { });
        inbox.Handle(new JsonObject { ["t"] = "file.start", ["id"] = "1", ["name"] = "a.bin", ["size"] = 10L });
        inbox.Handle(new JsonObject { ["t"] = "file.chunk", ["id"] = "1", ["data"] = "AAAA" });
        inbox.Abort();
        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task SendingStopsWhenTheLinkDrops()
    {
        var outbox = new FileOutbox(_ => Task.FromResult(false));
        Assert.False(await outbox.SendAsync(new MemoryStream(new byte[10]), "a", 10));
    }
}
