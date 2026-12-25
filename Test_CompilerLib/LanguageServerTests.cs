using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Aloe.Cli;

namespace Aloe.CompilerLib.Tests;

/// <summary>Decision 0111: the messages of <c>aloec lsp</c>.</summary>
public sealed class LanguageServerTests
{
    private const string Good = "function main(args: string[]): int {\n    return 0;\n}\n";
    private const string Bad = "function main(args: string[]): int {\n    let a: int = \"x\";\n    return 0;\n}\n";

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("aloe-lsp-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    /// <summary>A client connected to a server on another thread.</summary>
    private sealed class Client : IDisposable
    {
        private readonly AnonymousPipeServerStream _toServer = new(PipeDirection.Out);
        private readonly AnonymousPipeServerStream _fromServer = new(PipeDirection.In);
        private readonly Task<int> _server;
        private int _id;

        public Client(JsonObject? options = null, bool initialize = true)
        {
            var input = new AnonymousPipeClientStream(PipeDirection.In, _toServer.ClientSafePipeHandle);
            var output = new AnonymousPipeClientStream(PipeDirection.Out, _fromServer.ClientSafePipeHandle);
            _server = Task.Factory.StartNew(() =>
            {
                using (output) return new LanguageServer(input, output, TimeSpan.FromMilliseconds(30)).Run();
            }, TaskCreationOptions.LongRunning);
            if (!initialize) return;
            Assert.That(Request("initialize", new JsonObject { ["initializationOptions"] = options })["result"]!["capabilities"]!["documentFormattingProvider"]!.GetValue<bool>(), Is.True);
            Notify("initialized", new JsonObject());
        }

        public void SendRaw(string text) => _toServer.Write(Encoding.UTF8.GetBytes(text));

        public void Notify(string method, JsonObject? parameters)
            => LanguageServer.WriteMessage(_toServer, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

        /// <summary>Sends a request; diagnostics that arrive before the answer are dropped.</summary>
        public JsonObject Request(string method, JsonObject? parameters)
        {
            LanguageServer.WriteMessage(_toServer, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method, ["params"] = parameters });
            JsonObject answer;
            do answer = Read(); while (!answer.ContainsKey("id"));
            Assert.That(answer["id"]!.GetValue<int>(), Is.EqualTo(_id));
            return answer;
        }

        public JsonObject Read()
        {
            var read = Task.Run(() => LanguageServer.ReadMessage(_fromServer));
            Assert.That(read.Wait(TimeSpan.FromSeconds(120)), Is.True, "The server sent nothing.");
            Assert.That(read.Result, Is.Not.Null, "The server stopped.");
            return (JsonObject)JsonNode.Parse(read.Result)!;
        }

        /// <summary>The next diagnostics: the URI and "line:character-character message" of each.</summary>
        public (string Uri, string[] Items) Diagnostics()
        {
            var message = Read();
            Assert.That(message["method"]!.GetValue<string>(), Is.EqualTo("textDocument/publishDiagnostics"));
            return (message["params"]!["uri"]!.GetValue<string>(), message["params"]!["diagnostics"]!.AsArray().Select(item =>
                $"{item!["range"]!["start"]!["line"]}:{item["range"]!["start"]!["character"]}-{item["range"]!["end"]!["character"]} {item["message"]}").ToArray());
        }

        public void Open(string uri, string text)
            => Notify("textDocument/didOpen", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "aloe", ["version"] = 1, ["text"] = text } });

        public void Change(string uri, string text)
            => Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = 2 },
                ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text })
            });

        public void Close(string uri) => Notify("textDocument/didClose", Document(uri));

        public static JsonObject Document(string uri) => new() { ["textDocument"] = new JsonObject { ["uri"] = uri } };

        public int CloseInput()
        {
            _toServer.Dispose();
            return ExitCode();
        }

        public int ExitCode()
        {
            Assert.That(_server.Wait(TimeSpan.FromSeconds(120)), Is.True, "The server does not end.");
            return _server.Result;
        }

        public void Dispose()
        {
            _toServer.Dispose();
            _server.Wait(TimeSpan.FromSeconds(120));
            _fromServer.Dispose();
        }
    }

    private string PathOf(string name) => Path.Combine(_root, name.Replace('/', Path.DirectorySeparatorChar));

    // The form that VS Code sends: a lower-case drive letter and an escaped colon.
    private string UriOf(string name)
    {
        var uri = new Uri(PathOf(name)).AbsoluteUri;
        return OperatingSystem.IsWindows() ? "file:///" + char.ToLowerInvariant(uri[8]) + "%3A" + uri[10..] : uri;
    }

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathOf(name))!);
        File.WriteAllText(PathOf(name), text);
        return UriOf(name);
    }

    [Test]
    public void ErrorsAppearAndDisappear()
    {
        using var client = new Client();
        var uri = Write("a b.aloe", Good);
        client.Open(uri, Bad);
        var (from, items) = client.Diagnostics();
        Assert.That(from, Is.EqualTo(uri));
        Assert.That(items, Is.EqualTo(new[] { "1:8-9 Type mismatch: expected Int, found String." }));
        client.Change(uri, Good);
        Assert.That(client.Diagnostics(), Is.EqualTo((uri, Array.Empty<string>())));
        client.Change(uri, Bad.Replace("\n", "\r\n"));
        Assert.That(client.Diagnostics().Items, Has.Length.EqualTo(1));
        client.Close(uri); // the file on disk is good, and closed files are not checked
        Assert.That(client.Diagnostics().Items, Is.Empty);
    }

    [Test]
    public void AnErrorInAnImportedFileBelongsToThatFile()
    {
        using var client = new Client();
        var library = Write("util/a.aloe", "namespace util;\nfunction f(): int { return \"s\"; }\n");
        var main = Write("main.aloe", "import util.f;\nfunction main(args: string[]): int { return f(); }\n");
        client.Open(main, File.ReadAllText(PathOf("main.aloe")));
        var (from, items) = client.Diagnostics();
        Assert.That(new Uri(from).LocalPath, Is.EqualTo(new Uri(PathOf("util/a.aloe")).LocalPath).IgnoreCase);
        Assert.That(items, Has.Length.EqualTo(1).And.Some.StartsWith("1:"));
        // The unsaved text of the library is used for main too; its source root comes from its namespace.
        client.Open(library, "namespace util;\nfunction f(): int { return 1; }\n");
        Assert.That(client.Diagnostics().Items, Is.Empty);
    }

    [Test]
    public void PackageRootsAndTheSourceRootAreOptions()
    {
        var package = Write("packages/geo/src/geo/area.aloe", "namespace geo;\nfunction area(): int { return 1; }\n");
        var main = Write("src/app/main.aloe", Bad);
        using var client = new Client(new JsonObject { ["sourceRoot"] = PathOf("src"), ["packageRoots"] = new JsonArray(PathOf("packages/geo/src")) });
        client.Open(main, "import geo.area;\nfunction main(args: string[]): int { print(area()); return missing; }\n");
        Assert.That(client.Diagnostics().Items, Has.Length.EqualTo(1).And.Some.Contains("missing"));
        client.Open(package, "namespace geo;\nfunction area(): int { return missing2; }\n");
        var found = new[] { client.Diagnostics(), client.Diagnostics() };
        Assert.That(found.Single(item => item.Uri == package).Items, Has.Length.EqualTo(1).And.Some.Contains("missing2"));
    }

    [Test]
    public void FormattingReplacesTheWholeText()
    {
        using var client = new Client();
        var uri = UriOf("a.aloe");
        client.Open(uri, "function main(args:string[]):int{\nreturn 0;\n}");
        var edit = client.Request("textDocument/formatting", Client.Document(uri))["result"]!.AsArray().Single()!;
        Assert.That(edit["newText"]!.GetValue<string>(), Is.EqualTo(Good));
        Assert.That(edit["range"]!.ToJsonString(), Is.EqualTo("{\"start\":{\"line\":0,\"character\":0},\"end\":{\"line\":2,\"character\":1}}"));
        client.Change(uri, Good);
        Assert.That(client.Request("textDocument/formatting", Client.Document(uri))["result"]!.AsArray(), Is.Empty);
        client.Change(uri, "function f(");
        Assert.That(client.Request("textDocument/formatting", Client.Document(uri))["error"]!["message"]!.GetValue<string>(), Does.Contain("not closed"));
        Assert.That(client.Request("textDocument/formatting", Client.Document(UriOf("b.aloe")))["error"], Is.Not.Null);
    }

    private static JsonObject At(string uri, int line, int character)
    {
        var parameters = Client.Document(uri);
        parameters["position"] = new JsonObject { ["line"] = line, ["character"] = character };
        return parameters;
    }

    [Test]
    public void HoverAndDefinitionUseTheUnsavedText()
    {
        using var client = new Client();
        var library = Write("util/a.aloe", "namespace util;\nfunction f(): int { return 1; }\n");
        var main = Write("main.aloe", Good);
        client.Open(main, "import util.f;\nfunction main(args: string[]): int { return f(); }\n");
        Assert.That(client.Request("textDocument/hover", At(main, 1, 44))["result"]!["contents"]!["value"]!.GetValue<string>(), Is.EqualTo("```aloe\nfunction f(): int\n```"));
        var found = client.Request("textDocument/definition", At(main, 1, 45))["result"]!;
        Assert.That(new Uri(found["uri"]!.GetValue<string>()).LocalPath, Is.EqualTo(new Uri(PathOf("util/a.aloe")).LocalPath).IgnoreCase);
        Assert.That(found["range"]!.ToJsonString(), Is.EqualTo("{\"start\":{\"line\":1,\"character\":9},\"end\":{\"line\":1,\"character\":10}}"));

        client.Open(library, "namespace util;\n\n\nstruct P { field x: int; }\nfunction f(): int { let p: P = P { x: 1 }; return p.x; }\n");
        found = client.Request("textDocument/definition", At(main, 1, 44))["result"]!;
        Assert.That(found["uri"]!.GetValue<string>(), Is.EqualTo(library), "an open document keeps the URI of the client");
        Assert.That(found["range"]!["start"]!["line"]!.GetValue<int>(), Is.EqualTo(4));
        Assert.That(client.Request("textDocument/hover", At(library, 4, 52))["result"]!["contents"]!["value"]!.GetValue<string>(),
            Is.EqualTo("```aloe\nfield x: int\n```\n\nMember of `P`"));

        var none = client.Request("textDocument/hover", At(main, 0, 0));
        Assert.That(none.ContainsKey("result") && none["result"] == null, Is.True);
        Assert.That(client.Request("textDocument/definition", At(main, 99, 0))["result"], Is.Null);
        Assert.That(client.Request("textDocument/hover", At(main, -1, 0))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        Assert.That(client.Request("textDocument/hover", Client.Document(main))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        Assert.That(client.Request("textDocument/definition", At(UriOf("closed.aloe"), 0, 0))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
    }

    [Test]
    public void CompletionsUseTheUnsavedText()
    {
        using var client = new Client();
        var library = UriOf("app/shapes.aloe");
        Write("app/shapes.aloe", "namespace app;\n");
        client.Open(library, "namespace app;\nstruct Point { field x: int; field y: int; }\n");
        var main = UriOf("main.aloe");
        client.Open(main, "import app.Point;\nfunction main(args: string[]): int {\n    let p: Point = Point { x: 1, y: 2 };\n    print(p.);\n    return 0;\n}\n");
        var members = client.Request("textDocument/completion", At(main, 3, 12))["result"]!.AsArray();
        Assert.That(members.Select(item => item!.ToJsonString()), Is.EqualTo(new[]
        {
            "{\"label\":\"x\",\"kind\":5,\"sortText\":\"1x\",\"detail\":\"field x: int\",\"labelDetails\":{\"description\":\"Point\"}}",
            "{\"label\":\"y\",\"kind\":5,\"sortText\":\"1y\",\"detail\":\"field y: int\",\"labelDetails\":{\"description\":\"Point\"}}"
        }));
        var names = client.Request("textDocument/completion", At(main, 3, 10))["result"]!.AsArray().ToDictionary(item => item!["label"]!.GetValue<string>(), item => item!);
        Assert.That(names["p"]["kind"]!.GetValue<int>(), Is.EqualTo(6));
        Assert.That(names["Point"]["kind"]!.GetValue<int>(), Is.EqualTo(22));
        Assert.That(names["while"]["kind"]!.GetValue<int>(), Is.EqualTo(14));
        Assert.That(client.Request("textDocument/completion", At(main, 99, 0))["result"]!.AsArray(), Is.Empty);
        Assert.That(client.Request("textDocument/completion", Client.Document(main))["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
    }

    [Test]
    public void DocumentSymbolsAreATree()
    {
        using var client = new Client();
        var uri = UriOf("a.aloe");
        client.Open(uri, "enum E { A, B }\nclass C {\n    field n: int = 1;\n    public method m(): int { return missing; }\n}\n");
        var symbols = client.Request("textDocument/documentSymbol", Client.Document(uri))["result"]!.AsArray();
        Assert.That(symbols.Select(item => $"{item!["name"]} {item["kind"]}: {string.Join(' ', item["children"]!.AsArray().Select(child => $"{child!["name"]} {child["kind"]}"))}"),
            Is.EqualTo(new[] { "E 10: A 22 B 22", "C 5: n 8 m 6" }));
        Assert.That(symbols[1]!["range"]!.ToJsonString(), Is.EqualTo("{\"start\":{\"line\":1,\"character\":0},\"end\":{\"line\":4,\"character\":1}}"));
        Assert.That(symbols[1]!["selectionRange"]!.ToJsonString(), Is.EqualTo("{\"start\":{\"line\":1,\"character\":6},\"end\":{\"line\":1,\"character\":7}}"));
    }

    [Test]
    public void RequestsFollowTheProtocol()
    {
        using var client = new Client(initialize: false);
        Assert.That(client.Request("shutdown", null)["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32002));
        client.SendRaw("Content-Length: 1\r\n\r\n{");
        Assert.That(client.Request("initialize", new JsonObject())["result"], Is.Not.Null);
        Assert.That(client.Request("initialize", new JsonObject())["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32600));
        Assert.That(client.Request("textDocument/references", new JsonObject())["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32601));
        client.Notify("$/unknown", null);
        client.Open("untitled:Untitled-1", Bad);
        client.Notify("textDocument/didOpen", null);
        client.Notify("textDocument/didOpen", new JsonObject { ["textDocument"] = "text" });
        client.Notify("textDocument/didChange", new JsonObject { ["contentChanges"] = new JsonArray(1) });
        Assert.That(client.Request("textDocument/formatting", new JsonObject { ["textDocument"] = 1 })["error"]!["code"]!.GetValue<int>(), Is.EqualTo(-32602));
        var answer = client.Request("shutdown", null);
        Assert.That(answer.ContainsKey("result") && answer["result"] == null, Is.True);
        client.Notify("exit", null);
        Assert.That(client.ExitCode(), Is.EqualTo(0));
    }

    [Test]
    public void TheServerEndsWithItsClient()
    {
        using var closed = new Client();
        Assert.That(closed.CloseInput(), Is.EqualTo(1));
        using var broken = new Client();
        broken.SendRaw("Content-Length: x\r\n\r\n");
        Assert.That(broken.ExitCode(), Is.EqualTo(1));
        using var exited = new Client();
        exited.Notify("exit", null);
        Assert.That(exited.ExitCode(), Is.EqualTo(1));
    }
}
