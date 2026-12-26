'use strict'

// Start both sides of the test locally. No existing API, connection settings,
// credentials or uploads from the checkout are used by the test client.
const assert = require('node:assert/strict')
const { randomBytes } = require('node:crypto')
const http = require('node:http')
const { once } = require('node:events')
const { spawn } = require('node:child_process')
const { createInterface } = require('node:readline')
const fs = require('node:fs/promises')
const os = require('node:os')
const path = require('node:path')
const { setTimeout: delay } = require('node:timers/promises')

const repo = path.resolve(__dirname, '../..')
const binary = path.join(repo, 'src/BlobChatStorage.Api/bin/Release/net11.0/BlobChatStorage.Api.dll')
const site = path.resolve(process.env.BLOBCHAT_TEST_SITE || path.join(repo, 'artifacts/browser/wwwroot'))
const types = {
    '.js': 'text/javascript', '.mjs': 'text/javascript', '.html': 'text/html; charset=utf-8',
    '.json': 'application/json', '.wasm': 'application/wasm', '.css': 'text/css',
    '.png': 'image/png', '.svg': 'image/svg+xml', '.woff2': 'font/woff2'
}

async function start(server) {
    server.listen(0, '127.0.0.1')
    await once(server, 'listening')
    return 'http://127.0.0.1:' + server.address().port
}

function close(server) {
    return new Promise(resolve => {
        server.close(resolve)
        server.closeAllConnections()
    })
}

async function fixture(run) {
    await fs.access(binary)
    await fs.access(path.join(site, 'index.html'))
    const root = await fs.mkdtemp(path.join(os.tmpdir(), 'blobchat-browser-'))
    const storage = path.join(root, 'data')
    let child, closed, api, web, interrupted = false
    const server = http.createServer(async (req, res) => {
        try {
            const url = new URL(req.url, web)
            if (url.pathname === '/appsettings.json') {
                res.setHeader('content-type', 'application/json')
                return res.end(JSON.stringify({ ApiBaseUrl: api + '/' }))
            }
            const doc = ['/', '/plan', '/admin', '/login', '/chat/demo-chat'].includes(url.pathname)
            const file = path.resolve(site, doc ? 'index.html' : '.' + decodeURIComponent(url.pathname))
            if (!file.startsWith(site + path.sep)) throw new Error()
            const data = await fs.readFile(file)
            res.setHeader('content-type', types[path.extname(file)] || 'application/octet-stream')
            res.end(data)
        } catch { res.writeHead(404).end() }
    })

    async function stopApi() {
        if (!child?.pid) return
        if (child.exitCode === null && child.signalCode === null) child.kill('SIGTERM')
        const timeout = setTimeout(() => child.kill('SIGKILL'), 12000)
        try { await closed } finally { clearTimeout(timeout); child = null }
    }

    // Survive a process restart during one test, then discard both settings.
    const jwt = randomBytes(32).toString('base64')
    const links = randomBytes(32).toString('base64')

    async function startApi() {
        const env = {
            HOME: root, USERPROFILE: root, TMPDIR: root, TMP: root, TEMP: root, PATH: process.env.PATH,
            DOTNET_ENVIRONMENT: 'Development', ASPNETCORE_ENVIRONMENT: 'Development',
            DOTNET_NOLOGO: '1', DOTNET_CLI_TELEMETRY_OPTOUT: '1',
            JWT__SecretKey: jwt, SignedUrls__SecretKeyBase64: links,
            POSTGRES_CONNECTION: '', Storage__RootPath: storage, Cors__AllowedOrigins__0: web,
            OTEL_SDK_DISABLED: 'true', Logging__LogLevel__Default: 'Warning',
            'Logging__LogLevel__Microsoft.Hosting.Lifetime': 'Information'
        }
        for (const key of ['DOTNET_ROOT', 'SystemRoot', 'DOTNET_PROCESSOR_COUNT', 'DOTNET_GCHeapHardLimit'])
            if (process.env[key]) env[key] = process.env[key]
        assert.ok(!interrupted, 'Uruchomienie testu przerwano.')
        // Let Kestrel bind an ephemeral port. On restart keep the previous
        // origin and wait for THIS process to confirm ownership before any GET.
        child = spawn('dotnet', [binary, '--urls', api || 'http://127.0.0.1:0', '--contentRoot', root], {
            env, cwd: root, stdio: ['ignore', 'pipe', 'pipe'], windowsHide: true
        })
        let failure, bound, errorType
        child.once('error', error => { failure = error })
        closed = new Promise(resolve => {
            child.once('close', resolve)
            child.once('error', () => { if (!child.pid) resolve() })
        })
        for (const stream of [child.stdout, child.stderr]) {
            createInterface({ input: stream }).on('line', line => {
                const listen = line.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)
                if (listen) bound = listen[1]
                const type = line.match(/\b[A-Za-z.]+Exception\b/)
                if (type) errorType = type[0]
            })
        }
        const deadline = Date.now() + 45000
        while (Date.now() < deadline) {
            if (failure) throw failure
            if (child.exitCode !== null || child.signalCode !== null || interrupted)
                throw new Error('Zatrzymano API przed startem (' + (errorType || child.signalCode || child.exitCode) + ').')
            if (bound) {
                if (api) assert.equal(bound, api)
                api = bound
                try {
                    const reply = await fetch(api, { signal: AbortSignal.timeout(700) })
                    if ((await reply.json()).service === 'BlobChatStorage.Api') {
                        await fs.access(path.join(storage, 'blobs.db'))
                        await fs.access(path.join(storage, 'blobs.db-auth'))
                        return
                    }
                } catch { /* wait for this pair of isolated databases */ }
            }
            await delay(120)
        }
        throw new Error('API nie potwierdziło gotowości w wyznaczonym czasie.')
    }

    const interrupt = () => {
        interrupted = true
        child?.kill()
        server.closeAllConnections()
    }
    process.once('SIGINT', interrupt)
    process.once('SIGTERM', interrupt)
    try {
        web = await start(server)
        await startApi()
        await run({ web, api, async restart() { await stopApi(); await startApi() } })
    } finally {
        process.off('SIGINT', interrupt)
        process.off('SIGTERM', interrupt)
        await stopApi()
        await close(server)
        if (path.dirname(root) === path.resolve(os.tmpdir()) && path.basename(root).startsWith('blobchat-browser-'))
            await fs.rm(root, { force: true, recursive: true, maxRetries: 3 })
    }
}

module.exports = { fixture }
