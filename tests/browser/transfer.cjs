'use strict'

const assert = require('node:assert/strict')
const fs = require('node:fs/promises')
const { chromium, firefox, webkit } = require('playwright')
const { default: AxeBuilder } = require('@axe-core/playwright')
const { fixture } = require('./fixture.cjs')
const { setTimeout: delay } = require('node:timers/promises')

async function check(browser, { web, api, restart }) {
    const context = await browser.newContext({ locale: 'pl-PL', acceptDownloads: true })
    const page = await context.newPage()
    page.setDefaultTimeout(20000)
    const calls = [], errors = [], external = []
    const button = name => page.getByRole('button', { name, exact: true })
    const click = name => button(name).click()
    const ready = name => button(name).waitFor()
    const progress = percent => page.locator('[role="progressbar"][aria-valuenow="' + percent + '"]').waitFor()
    const picker = page.locator('#source-picker')
    const newTransfer = () => click('Nowy transfer')
    const partNumbers = () => calls.filter(url => url.includes('/chunk/')).map(url => Number(url.split('/').pop()))
    page.on('pageerror', error => errors.push(error.name))
    await context.route('**/*', route => {
        const { origin, pathname } = new URL(route.request().url())
        if (origin === api && route.request().method() !== 'OPTIONS') calls.push(pathname)
        if ([web, api, 'null'].includes(origin)) return route.continue()
        external.push(origin)
        return route.abort()
    })

    async function inspect(width) {
        await page.setViewportSize({ width, height: 900 })
        await page.evaluate(() => document.fonts.ready)
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
        assert.ok(overflow <= 0, 'Poziome przewijanie przy ' + width + ' px')
        const report = await new AxeBuilder({ page })
            .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
        assert.deepEqual(report.violations.map(v => ({ id: v.id, nodes: v.nodes.map(n => ({ element: n.target, detail: n.failureSummary })) })), [])
    }

    async function download() {
        const event = page.waitForEvent('download')
        await click('Pobierz plik')
        const saved = await event
        const data = await fs.readFile(await saved.path())
        await saved.delete()
        return { name: saved.suggestedFilename(), data }
    }

    try {
        await page.goto(web)
        await ready('Wyślij całość')
        for (const width of [1440, 980, 768, 390, 320]) await inspect(width)
        await page.setViewportSize({ width: 1120, height: 890 })
        assert.equal(calls.length, 0)
        await click('Wyślij jedną część')
        await ready('Wznów wysyłkę')
        await progress(13)
        await inspect(390)
        await page.reload()
        await ready('Wznów wysyłkę')
        await click('Wznów wysyłkę')
        await ready('Pobierz plik')
        await progress(100)
        const example = await download()
        assert.equal(example.name, 'szlak.csv')
        const expected = ['sekunda,wysokosc_m,wiatr_kmh']
        for (let i = 0; i < 18000; i++)
            expected.push([String(i).padStart(5, '0'), 1220 + Math.floor(Math.min(i, 17999 - i) / 10),
                10 + i % 25].join(','))
        assert.ok(example.data.equals(Buffer.from(expected.join('\n') + '\n')))
        assert.deepEqual(partNumbers(), [0, 1, 2, 3, 4, 5, 6, 7])
        await inspect(320)
        await newTransfer()

        calls.length = 0
        const name = 'Łódź + zażółć (1).bin'
        const original = Buffer.alloc(524301)
        for (let n = 0; n < original.length; n++) original[n] = (n * 17 + 3) % 251
        const choose = buffer => picker.setInputFiles({ name, mimeType: 'application/octet-stream', buffer })
        await choose(Buffer.alloc(0))
        await page.getByRole('alert').filter({ hasText: 'niepusty' }).waitFor()
        await choose(original)
        await page.getByText(name, { exact: true }).waitFor()
        assert.equal(calls.length, 0)
        await click('Wyślij jedną część')
        await ready('Wznów wysyłkę')
        await restart()
        await page.reload()
        await page.getByText('Wskaż oryginalny plik', { exact: true }).waitFor()
        const wrong = Buffer.from(original)
        wrong[0]++
        await choose(wrong)
        await page.getByRole('alert').filter({ hasText: 'inną zawartość' }).waitFor()
        assert.deepEqual(partNumbers(), [0])
        await choose(original)
        await ready('Wznów wysyłkę')
        await click('Wznów wysyłkę')
        await ready('Pobierz plik')
        const result = await download()
        assert.equal(result.name, name)
        assert.ok(result.data.equals(original))
        assert.deepEqual(partNumbers(), [0, 1, 2, 3, 4, 5, 6, 7])
        await newTransfer()

        // Hold one request. A pause must release the UI even if the transfer stalls.
        const held = Promise.withResolvers()
        const release = Promise.withResolvers()
        const slow = async route => {
            if (route.request().method() !== 'POST') return route.fallback()
            held.resolve()
            await release.promise
            await route.abort().catch(() => {})
        }
        await page.route('**/chunk/1', slow)
        try {
            await click('Wyślij całość')
            assert.equal(await Promise.race([
                held.promise.then(() => true), delay(10000, false, { ref: false })
            ]), true)
            await ready('Wstrzymaj')
            await click('Wstrzymaj')
            await button('Wznów wysyłkę').waitFor({ timeout: 5000 })
        } finally {
            release.resolve()
            await page.unroute('**/chunk/1', slow)
        }
        const resumed = page.waitForResponse(r => r.url().endsWith('/resume') && r.request().method() === 'GET')
        await click('Odśwież postęp')
        assert.deepEqual((await (await resumed).json()).uploadedChunks, [0])
        await progress(13)
        await click('Anuluj transfer')
        await ready('Wyślij całość')
        await progress(0)
        await page.reload()
        await ready('Wyślij całość')
        await progress(0)

        // Lose the response, after the API has really committed the final file.
        // On the next click the client must discover that result via /resume.
        calls.length = 0
        let saved = 0
        const lostReply = async route => {
            if (route.request().method() !== 'POST') return route.fallback()
            const response = await route.fetch()
            if (response.ok()) saved++
            await response.dispose()
            await route.abort()
        }
        await page.route('**/finalize', lostReply)
        try {
            await click('Wyślij całość')
            await page.getByRole('alert').filter({ hasText: 'Brak potwierdzenia' }).waitFor()
        } finally { await page.unroute('**/finalize', lostReply) }
        assert.equal(saved, 1)
        await click('Scal plik')
        await ready('Pobierz plik')
        assert.deepEqual(partNumbers(), [0, 1, 2, 3, 4, 5, 6, 7])
        assert.equal(calls.filter(url => url.endsWith('/finalize')).length, 0)
        await newTransfer()

        // A cancelled transfer in another client must not keep a dead bookmark.
        calls.length = 0
        await click('Wyślij jedną część')
        await ready('Wznów wysyłkę')
        const endpoint = calls.find(route => route.endsWith('/chunk/0')).split('/chunk/')[0]
        const cancel = await context.request.delete(api + endpoint)
        assert.ok(cancel.ok())
        await page.reload()
        await ready('Zacznij od nowa')
        await page.reload()
        await ready('Wyślij całość')
        await progress(0)

        await page.getByRole('link', { name: 'Podział pliku' }).click()
        await click('Odbierz ostatnią')
        await progress(14.3)
        await inspect(320)
        await click('Odbierz resztę')
        await progress(100)
        await page.getByLabel('Rozmiar części w B').fill('0')
        await page.getByRole('alert').filter({ hasText: 'dodatni' }).waitFor()
        await click('Przywróć przykład')
        await progress(0)
        await page.getByRole('link', { name: 'Zaloguj się' }).click()
        await page.locator('#email').waitFor()
        await inspect(390)
        assert.deepEqual(errors, [])
        assert.deepEqual(external, [])
    } finally { await context.close() }
}

async function main() {
    const names = process.argv.slice(2)
    for (const name of names.length ? names : ['chromium']) {
        const engine = { chromium, firefox, webkit }[name]
        assert.ok(engine, 'Użyj chromium, firefox lub webkit.')
        const browser = await engine.launch({ headless: true })
        try {
            await fixture(host => check(browser, host))
            console.log('verified ' + name + ' | restart, 2 pliki, zgodność bajtów, anulowanie, kalkulator, axe')
        } finally { await browser.close() }
    }
}

main().catch(error => {
    console.error(error)
    process.exitCode = 1
})
