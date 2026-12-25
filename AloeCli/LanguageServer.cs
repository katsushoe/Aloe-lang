using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aloe.CompilerLib;

namespace Aloe.Cli;

/// <summary>
/// Decision 0111: <c>aloec lsp</c>, a Language Server Protocol server on standard input and output.
/// It reports errors and warnings while the user types, and formats documents.
/// </summary>
internal sealed class LanguageServer
{
    private const int MethodNotFound = -32601, InvalidParams = -32602, ServerNotInitialized = -32002, InvalidRequest = -32600, RequestFailed = -32803;
    private const int MaxMessageBytes = 64 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed record Document(string Uri, string Text);

    private sealed class RequestException(int code, string message) : Exception(message)
    {
        public int Code { get; } = code;
    }

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly TimeSpan _checkDelay;
    private readonly BlockingCollection<JsonObject> _messages = new();
    private readonly Dictionary<string, Document> _documents = new(PathComparer); // open documents by full path
    private Dictionary<string, string> _published = new(PathComparer);            // path -> URI of the last non-empty diagnostics
    private string? _sourceRoot;
    private IReadOnlyList<string> _packageRoots = [];
    private bool _initialized, _shutdown, _checkNeeded;

    public LanguageServer(Stream input, Stream output, TimeSpan? checkDelay = null)
    {
        _input = input;
        _output = output;
        _checkDelay = checkDelay ?? TimeSpan.FromMilliseconds(300);
    }

    /// <summary>Runs until <c>exit</c> or the end of the input; the result is the exit code of the process.</summary>
    public int Run()
    {
        new Thread(ReadMessages) { IsBackground = true, Name = "LSP input" }.Start();
        while (true)
        {
            // A check starts only when no message arrives for a moment, so typing does not queue up checks.
            if (!_messages.TryTake(out var message, _checkNeeded ? _checkDelay : Timeout.InfiniteTimeSpan))
            {
                if (_messages.IsCompleted) return 1; // the client went away without exit
                _checkNeeded = false;
                PublishDiagnostics();
                continue;
            }
            if (Text(message["method"]) == "exit") return _shutdown ? 0 : 1;
            Handle(message);
        }
    }

    // ---- messages ----

    private void ReadMessages()
    {
        try
        {
            while (ReadMessage(_input) is { } body)
            {
                JsonNode? node;
                try
                {
                    node = JsonNode.Parse(body);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (node is JsonObject message) _messages.Add(message);
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ObjectDisposedException)
        {
            Console.Error.WriteLine($"aloec lsp: {exception.Message}");
        }
        finally
        {
            _messages.CompleteAdding();
        }
    }

    /// <summary>Reads one message; null at the end of the input.</summary>
    internal static byte[]? ReadMessage(Stream input)
    {
        var length = -1;
        while (true)
        {
            var header = new StringBuilder();
            int value;
            while ((value = input.ReadByte()) is not ('\n' or -1))
            {
                header.Append((char)value);
                if (header.Length > 1024) throw new InvalidDataException("The message header is too long.");
            }
            if (value == -1) return null;
            var line = header.ToString().TrimEnd('\r');
            if (line.Length == 0) break;
            var colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                !int.TryParse(line[(colon + 1)..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length))
                throw new InvalidDataException("Content-Length is not a number.");
        }
        if (length is < 0 or > MaxMessageBytes) throw new InvalidDataException("Content-Length is missing or too large.");
        var body = new byte[length];
        input.ReadExactly(body);
        return body;
    }

    internal static void WriteMessage(Stream output, JsonNode message)
    {
        var body = Utf8.GetBytes(message.ToJsonString());
        output.Write(Utf8.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        output.Write(body);
        output.Flush();
    }

    private void Handle(JsonObject message)
    {
        if (Text(message["method"]) is not { } method) return; // a response; the server sends no requests
        var isRequest = message.ContainsKey("id");
        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]?.DeepClone() };
        try
        {
            if (!_initialized && method != "initialize")
            {
                if (!isRequest) return;
                throw new RequestException(ServerNotInitialized, "The server is not initialized.");
            }
            if (_shutdown && isRequest) throw new RequestException(InvalidRequest, "The server is shutting down.");
            var parameters = message["params"] as JsonObject ?? new JsonObject();
            if (isRequest) reply["result"] = HandleRequest(method, parameters);
            else HandleNotification(method, parameters);
        }
        catch (RequestException exception)
        {
            reply["error"] = new JsonObject { ["code"] = exception.Code, ["message"] = exception.Message };
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            // A parameter does not have the expected JSON type; a notification has no answer.
            reply["error"] = new JsonObject { ["code"] = InvalidParams, ["message"] = exception.Message };
        }
        if (isRequest) WriteMessage(_output, reply);
    }

    private JsonNode? HandleRequest(string method, JsonObject parameters)
    {
        switch (method)
        {
            case "initialize":
                if (_initialized) throw new RequestException(InvalidRequest, "The server is already initialized.");
                return Initialize(parameters);
            case "shutdown":
                _shutdown = true;
                return null;
            case "textDocument/formatting":
                return Format(parameters);
            default:
                throw new RequestException(MethodNotFound, $"Unknown method: {method}");
        }
    }

    private void HandleNotification(string method, JsonObject parameters)
    {
        switch (method)
        {
            case "textDocument/didOpen":
                SetText(parameters["textDocument"], Text(parameters["textDocument"]?["text"]));
                break;
            case "textDocument/didChange": // full synchronization: the last change holds the whole text
                SetText(parameters["textDocument"], Text((parameters["contentChanges"] as JsonArray)?.LastOrDefault()?["text"]));
                break;
            case "textDocument/didClose":
                if (PathOf(parameters["textDocument"]) is { } path && _documents.Remove(path)) _checkNeeded = true;
                break;
            case "textDocument/didSave" or "workspace/didChangeWatchedFiles":
                _checkNeeded = true;
                break;
        }
    }

    private JsonObject Initialize(JsonObject parameters)
    {
        var options = parameters["initializationOptions"] as JsonObject;
        _sourceRoot = Text(options?["sourceRoot"]) is { Length: > 0 } root ? FullPath(root) : null;
        _packageRoots = (options?["packageRoots"] as JsonArray ?? []).Select(Text).OfType<string>().Where(item => item.Length > 0)
            .Select(FullPath).Distinct(PathComparer).ToList();
        _initialized = true;
        return new JsonObject
        {
            ["capabilities"] = new JsonObject
            {
                ["positionEncoding"] = "utf-16",
                ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 1, ["save"] = true },
                ["documentFormattingProvider"] = true
            },
            ["serverInfo"] = new JsonObject { ["name"] = "aloec" }
        };
    }

    private static string FullPath(string path)
    {
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (ArgumentException)
        {
            throw new RequestException(InvalidParams, $"Not a folder path: {path}");
        }
    }

    private void SetText(JsonNode? document, string? text)
    {
        if (text == null || PathOf(document) is not { } path) return;
        _documents[path] = new Document(Text(document!["uri"])!, text);
        _checkNeeded = true;
    }

    // ---- diagnostics ----

    private void PublishDiagnostics()
    {
        var texts = _documents.ToDictionary(pair => pair.Key, pair => pair.Value.Text, PathComparer);
        var found = new Dictionary<string, List<AloeDiagnostic>>(PathComparer);
        foreach (var (path, text) in texts)
        {
            var root = _sourceRoot ?? AloeSourceOptions.FindSourceRoot(path, text);
            // A file opened from a package is checked with that package as its source root.
            if (_packageRoots.FirstOrDefault(package => IsInside(path, package)) is { } own) root = own;
            var options = new AloeSourceOptions
            {
                SourceRoot = root, SourceTexts = texts, PackageRoots = _packageRoots.Where(package => !PathComparer.Equals(package, root)).ToList()
            };
            foreach (var diagnostic in new AloeCompiler().CheckFile(path, options))
            {
                if (!found.TryGetValue(diagnostic.Path, out var list)) found.Add(diagnostic.Path, list = []);
                // Two open files can reach the same file. Its own check spells its names as the source does, so that message is kept.
                var same = list.FindIndex(item => item.Line == diagnostic.Line && item.Column == diagnostic.Column && item.IsWarning == diagnostic.IsWarning);
                if (same < 0) list.Add(diagnostic);
                else if (PathComparer.Equals(diagnostic.Path, path)) list[same] = diagnostic;
            }
        }

        var published = new Dictionary<string, string>(PathComparer);
        foreach (var (path, list) in found)
        {
            var uri = _documents.TryGetValue(path, out var document) ? document.Uri : new Uri(path).AbsoluteUri;
            published.Add(path, uri);
            var lines = Lines(texts.GetValueOrDefault(path) ?? ReadFile(path));
            Publish(uri, new JsonArray(list.OrderBy(item => item.Line).ThenBy(item => item.Column).Select(item => ToJson(item, lines)).ToArray()));
        }
        foreach (var (path, uri) in _published)
            if (!published.TryGetValue(path, out var current) || current != uri) Publish(uri, []);
        _published = published;
    }

    private void Publish(string uri, JsonArray diagnostics)
        => WriteMessage(_output, new JsonObject
        {
            ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics",
            ["params"] = new JsonObject { ["uri"] = uri, ["diagnostics"] = diagnostics }
        });

    private static JsonNode ToJson(AloeDiagnostic diagnostic, string[] lines)
    {
        var line = Math.Min(diagnostic.Line, lines.Length) - 1;
        var start = Math.Min(diagnostic.Column - 1, lines[line].Length);
        var json = new JsonObject
        {
            ["range"] = Range(line, start, line, TokenEnd(lines[line], start)),
            ["severity"] = diagnostic.IsWarning ? 2 : 1,
            ["source"] = "aloe",
            ["message"] = diagnostic.Message
        };
        if (diagnostic.Code != null) json["code"] = diagnostic.Code;
        return json;
    }

    /// <summary>The end of the word or literal at a position, for the underline; one character for a symbol.</summary>
    private static int TokenEnd(string line, int start)
    {
        if (start >= line.Length) return start;
        var end = start + 1;
        if (line[start] is '"' or '\'')
        {
            while (end < line.Length && line[end] != line[start]) end += line[end] == '\\' ? 2 : 1;
            return Math.Min(end + 1, line.Length);
        }
        if (char.IsAsciiLetterOrDigit(line[start]) || line[start] == '_')
            while (end < line.Length && (char.IsAsciiLetterOrDigit(line[end]) || line[end] == '_')) end++;
        return end;
    }

    // ---- formatting ----

    private JsonArray Format(JsonObject parameters)
    {
        if (PathOf(parameters["textDocument"]) is not { } path || !_documents.TryGetValue(path, out var document))
            throw new RequestException(InvalidParams, "The document is not open.");
        string formatted;
        try
        {
            formatted = AloeFormatter.Format(document.Text);
        }
        catch (AloeFormatException exception)
        {
            throw new RequestException(RequestFailed, exception.Message);
        }
        if (formatted == document.Text) return [];
        var lines = Lines(document.Text);
        return [new JsonObject { ["range"] = Range(0, 0, lines.Length - 1, lines[^1].Length), ["newText"] = formatted }];
    }

    // ---- helpers ----

    private static JsonObject Range(int startLine, int startCharacter, int endLine, int endCharacter)
        => new()
        {
            ["start"] = new JsonObject { ["line"] = startLine, ["character"] = startCharacter },
            ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter }
        };

    private static string[] Lines(string text) => text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    private static string ReadFile(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static bool IsInside(string path, string folder)
        => path.StartsWith(folder + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The full path of a document; null when it is not a file on disk.</summary>
    private static string? PathOf(JsonNode? document)
    {
        // VS Code writes the colon of a drive as %3A, which System.Uri does not take as a drive.
        if (Text(document?["uri"]) is not { } text ||
            !Uri.TryCreate(text.Replace("%3A", ":", StringComparison.OrdinalIgnoreCase), UriKind.Absolute, out var uri) || !uri.IsFile)
            return null;
        return Path.GetFullPath(uri.LocalPath);
    }
}
