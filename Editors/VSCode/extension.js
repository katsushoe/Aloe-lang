// Decisions 0111 to 0113: connects VS Code to `aloec lsp`. Plain JavaScript without packages, so the extension needs no npm.
'use strict';

const vscode = require('vscode');
const childProcess = require('child_process');
const fs = require('fs');
const path = require('path');

const RESTART_LIMIT = 3; // restarts after a crash within one minute

/** One running `aloec lsp` process. */
class Server {
    constructor(command, options, diagnostics, output, onExit) {
        this.output = output;
        this.diagnostics = diagnostics;
        this.pending = new Map();
        this.nextId = 1;
        this.received = Buffer.alloc(0);
        this.ended = false;
        this.process = childProcess.spawn(command, ['lsp'], { stdio: 'pipe', windowsHide: true });
        this.process.stdout.on('data', data => this.receive(data));
        this.process.stderr.on('data', data => output.append(data.toString()));
        this.process.stdin.on('error', () => { }); // the exit event reports a lost process
        const end = reason => {
            if (this.ended) return;
            this.ended = true;
            for (const { reject } of this.pending.values()) reject(new Error('The Aloe language server stopped.'));
            this.pending.clear();
            diagnostics.clear();
            onExit(reason);
        };
        this.process.on('error', error => end(error.message));
        this.process.on('exit', code => end(`exit code ${code}`));
        this.ready = this.request('initialize', { processId: process.pid, rootUri: null, capabilities: {}, initializationOptions: options })
            .then(() => this.send({ method: 'initialized', params: {} }));
        this.ready.catch(() => { }); // `end` reports it
    }

    send(message) {
        if (this.ended) return;
        const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...message }), 'utf8');
        this.process.stdin.write(`Content-Length: ${body.length}\r\n\r\n`);
        this.process.stdin.write(body);
    }

    request(method, params) {
        return new Promise((resolve, reject) => {
            if (this.ended) return reject(new Error('The Aloe language server is not running.'));
            const id = this.nextId++;
            this.pending.set(id, { resolve, reject });
            this.send({ id, method, params });
        });
    }

    notify(method, params) {
        this.ready.then(() => this.send({ method, params }), () => { });
    }

    receive(data) {
        this.received = Buffer.concat([this.received, data]);
        for (;;) {
            const headerEnd = this.received.indexOf('\r\n\r\n');
            if (headerEnd < 0) return;
            const length = /Content-Length: *(\d+)/i.exec(this.received.toString('ascii', 0, headerEnd));
            if (!length) {
                this.output.appendLine('The Aloe language server sent an invalid message.');
                this.process.kill();
                return;
            }
            const end = headerEnd + 4 + Number(length[1]);
            if (this.received.length < end) return;
            const message = JSON.parse(this.received.toString('utf8', headerEnd + 4, end));
            this.received = this.received.subarray(end);
            this.handle(message);
        }
    }

    handle(message) {
        if (message.method === 'textDocument/publishDiagnostics') {
            this.diagnostics.set(vscode.Uri.parse(message.params.uri), message.params.diagnostics.map(toDiagnostic));
            return;
        }
        const waiting = this.pending.get(message.id);
        if (!waiting) return;
        this.pending.delete(message.id);
        if (message.error) waiting.reject(new Error(message.error.message));
        else waiting.resolve(message.result);
    }

    async stop() {
        if (this.ended) return;
        const timer = setTimeout(() => this.process.kill(), 2000);
        const exited = new Promise(resolve => this.process.once('exit', resolve));
        try {
            await this.request('shutdown');
            this.send({ method: 'exit' });
            await exited;
        } catch {
            // the process has already gone
        } finally {
            clearTimeout(timer);
        }
    }
}

function toRange(range) {
    return new vscode.Range(range.start.line, range.start.character, range.end.line, range.end.character);
}

function toDiagnostic(item) {
    const severity = item.severity === 2 ? vscode.DiagnosticSeverity.Warning : vscode.DiagnosticSeverity.Error;
    const diagnostic = new vscode.Diagnostic(toRange(item.range), item.message, severity);
    diagnostic.source = item.source;
    diagnostic.code = item.code;
    return diagnostic;
}

// The symbol kinds of VS Code are those of the protocol minus one.
function toSymbol(item) {
    const symbol = new vscode.DocumentSymbol(item.name, item.detail, item.kind - 1, toRange(item.range), toRange(item.selectionRange));
    symbol.children = item.children.map(toSymbol);
    return symbol;
}

// The completion kinds of VS Code are those of the protocol minus one.
function toCompletion(item) {
    const completion = new vscode.CompletionItem({ label: item.label, description: item.labelDetails?.description }, item.kind - 1);
    completion.detail = item.detail;
    completion.sortText = item.sortText;
    return completion;
}

const isAloe = document => document.languageId === 'aloe' && document.uri.scheme === 'file';

/** The full path of the compiler. PATH is searched here because Windows would also run a program from the current folder. */
function findCompiler(setting) {
    const isFile = file => { try { return fs.statSync(file).isFile(); } catch { return false; } };
    if (path.isAbsolute(setting)) return isFile(setting) ? setting : undefined;
    if (setting !== path.basename(setting)) return undefined;
    const names = process.platform === 'win32' && !path.extname(setting) ? [`${setting}.exe`] : [setting];
    for (const folder of (process.env.PATH || '').split(path.delimiter).filter(item => path.isAbsolute(item)))
        for (const name of names)
            if (isFile(path.join(folder, name))) return path.join(folder, name);
    return undefined;
}

/** Relative folders in the settings are relative to the first workspace folder. */
function resolveFolder(folder) {
    const root = vscode.workspace.workspaceFolders?.[0]?.uri.fsPath;
    return !folder || path.isAbsolute(folder) || !root ? folder : path.join(root, folder);
}

let stopServer = async () => { };

function activate(context) {
    const output = vscode.window.createOutputChannel('Aloe');
    const diagnostics = vscode.languages.createDiagnosticCollection('aloe');
    let server;
    let crashes = [];
    let stopping = false;
    let restarting = Promise.resolve();

    function start() {
        if (stopping || server || !vscode.workspace.isTrusted) return;
        const settings = vscode.workspace.getConfiguration('aloe');
        const setting = settings.get('compilerPath') || 'aloec';
        const command = findCompiler(setting);
        if (!command) {
            output.appendLine(`The Aloe compiler was not found: ${setting}`);
            vscode.window.showWarningMessage(
                `The Aloe compiler "${setting}" was not found. Set "aloe.compilerPath" to the full path of aloec to see errors and to format.`,
                'Open Settings').then(choice => {
                if (choice) vscode.commands.executeCommand('workbench.action.openSettings', 'aloe.compilerPath');
            });
            return;
        }
        output.appendLine(`Starting ${command} lsp`);
        const options = {
            sourceRoot: resolveFolder(settings.get('sourceRoot')),
            packageRoots: (settings.get('packageRoots') || []).map(resolveFolder)
        };
        const started = new Server(command, options, diagnostics, output, reason => {
            if (server !== started) return; // stopped on purpose
            server = undefined;
            output.appendLine(`The Aloe language server stopped (${reason}).`);
            crashes = [...crashes.filter(time => Date.now() - time < 60000), Date.now()];
            if (crashes.length <= RESTART_LIMIT) start();
            else vscode.window.showErrorMessage('The Aloe language server stopped several times. See the output "Aloe".');
        });
        server = started;
        for (const document of vscode.workspace.textDocuments) open(document);
    }

    function open(document) {
        if (!isAloe(document)) return;
        server?.notify('textDocument/didOpen', {
            textDocument: { uri: document.uri.toString(), languageId: 'aloe', version: document.version, text: document.getText() }
        });
    }

    async function stop() {
        const stopped = server;
        server = undefined;
        await stopped?.stop();
        diagnostics.clear();
    }

    function restart() {
        crashes = [];
        restarting = restarting.then(stop).then(start);
        return restarting;
    }

    stopServer = async () => { stopping = true; await restarting; await stop(); };

    const watcher = vscode.workspace.createFileSystemWatcher('**/*.aloe');
    const selector = { language: 'aloe', scheme: 'file' };

    /** The answer to a request about a document; undefined when there is none. */
    async function ask(method, document, position) {
        if (!server) return undefined;
        try {
            await server.ready;
            return await server.request(method, { textDocument: { uri: document.uri.toString() }, position });
        } catch (error) {
            output.appendLine(`${method}: ${error.message}`);
            return undefined;
        }
    }

    const filesChanged = () => server?.notify('workspace/didChangeWatchedFiles', { changes: [] });
    context.subscriptions.push(
        output, diagnostics, watcher,
        watcher.onDidCreate(filesChanged), watcher.onDidChange(filesChanged), watcher.onDidDelete(filesChanged),
        vscode.workspace.onDidOpenTextDocument(open),
        vscode.workspace.onDidChangeTextDocument(({ document, contentChanges }) => {
            if (isAloe(document) && contentChanges.length > 0)
                server?.notify('textDocument/didChange', {
                    textDocument: { uri: document.uri.toString(), version: document.version }, contentChanges: [{ text: document.getText() }]
                });
        }),
        vscode.workspace.onDidCloseTextDocument(document => {
            if (isAloe(document)) server?.notify('textDocument/didClose', { textDocument: { uri: document.uri.toString() } });
        }),
        vscode.workspace.onDidChangeConfiguration(event => { if (event.affectsConfiguration('aloe')) restart(); }),
        vscode.workspace.onDidGrantWorkspaceTrust(start),
        vscode.commands.registerCommand('aloe.restartServer', restart),
        vscode.languages.registerDocumentFormattingEditProvider(selector, {
            async provideDocumentFormattingEdits(document) {
                if (!server) return [];
                try {
                    await server.ready;
                    const edits = await server.request('textDocument/formatting', { textDocument: { uri: document.uri.toString() }, options: {} });
                    return edits.map(edit => vscode.TextEdit.replace(toRange(edit.range), edit.newText));
                } catch (error) {
                    output.appendLine(`Not formatted: ${error.message}`); // the reason is also shown as an error in the source
                    return [];
                }
            }
        }),
        vscode.languages.registerHoverProvider(selector, {
            async provideHover(document, { line, character }) {
                const hover = await ask('textDocument/hover', document, { line, character });
                return hover ? new vscode.Hover(new vscode.MarkdownString(hover.contents.value)) : undefined;
            }
        }),
        vscode.languages.registerDefinitionProvider(selector, {
            async provideDefinition(document, { line, character }) {
                const found = await ask('textDocument/definition', document, { line, character });
                return found ? new vscode.Location(vscode.Uri.parse(found.uri), toRange(found.range)) : undefined;
            }
        }),
        vscode.languages.registerDocumentSymbolProvider(selector, {
            async provideDocumentSymbols(document) {
                return (await ask('textDocument/documentSymbol', document) || []).map(toSymbol);
            }
        }),
        vscode.languages.registerCompletionItemProvider(selector, {
            async provideCompletionItems(document, { line, character }) {
                return (await ask('textDocument/completion', document, { line, character }) || []).map(toCompletion);
            }
        }, '.'));
    start();
}

module.exports = { activate, deactivate: () => stopServer() };
