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

    async function checkMeter(bytes, total, expected, groupsReceived = expected) {
        const bar = page.getByRole('progressbar')
        await bar.waitFor()
        const actual = await bar.evaluate(track => {
            const width = node => node.getBoundingClientRect().width
            // Some CSSOM serializers round a positive subpixel width to 0%.
            // Check the original percentage separately from rendered geometry.
            const rawPercent = node => Number(node.getAttribute('style').match(/width:\s*([0-9.]+)%/)[1])
            return {
                width: width(track),
                groups: [...track.children].map(width),
                percents: [...track.children].map(rawPercent),
                filled: [...track.querySelectorAll('i')].map(rawPercent),
                markers: [...track.children].map(node => {
                    const mark = getComputedStyle(node.querySelector('i'), '::after')
                    const gap = getComputedStyle(node, '::after')
                    return { mark: mark.width, left: mark.left, right: mark.right, gap: gap.width }
                }),
                fill: [...track.querySelectorAll('i')].reduce((sum, item) => sum + width(item), 0)
            }
        })
        assert.ok(actual.width > 0)
        assert.equal(actual.groups.length, expected.length)
        // Allow subpixel rounding of each group's layout in the browser.
        assert.ok(Math.abs(actual.fill - actual.width * Number(bytes) / Number(total)) <= 1, JSON.stringify(actual))
        for (const [i, size] of expected.entries()) {
            assert.ok(Math.abs(actual.groups[i] - actual.width * Number(size) / Number(total)) <= 1, JSON.stringify(actual))
            // Subpixel parts still need a positive share in the style.
            const expectedPercent = 100 * Number(size) / Number(total)
            assert.ok(actual.percents[i] > 0 && Math.abs(actual.percents[i] - expectedPercent) < expectedPercent / 10000)
            const relativeFill = 100 * Number(groupsReceived[i]) / Number(size)
            if (groupsReceived[i] > 0) {
                assert.equal(actual.markers[i].mark, '3px')
                assert.ok(actual.filled[i] > 0)
                if (i === expected.length - 1 && groupsReceived[i] === size) assert.equal(actual.markers[i].right, '0px')
                else assert.equal(actual.markers[i].left, '0px')
            }
            else assert.notEqual(actual.markers[i].mark, '3px')
            if (groupsReceived[i] < size) assert.equal(actual.markers[i].gap, '3px')
            else assert.notEqual(actual.markers[i].gap, '3px')
            assert.ok(Math.abs(actual.filled[i] - relativeFill) < 0.001)
        }
        const label = await bar.getAttribute('aria-valuetext')
        assert.ok(label.endsWith(bytes + ' z ' + total + ' B'), label)
        if (total === 8388610 && bytes !== total) {
            assert.equal(groupsReceived.at(-1) === 2 ? actual.markers.at(-1).mark : actual.markers.at(-1).gap, '3px')
            const text = new Map([[2, 'poniżej 0,1%'], [4194306, '50%'], [8388608, 'ponad 99,9%']])
            assert.equal(label.split(', ')[0], text.get(bytes), label)
        }
    }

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
            const sending = page.locator('.meter-track > .in-flight')
            await sending.waitFor()
            assert.equal(await sending.count(), 1)
            assert.equal(await sending.evaluate(node => node === node.parentElement.children[1]), true)
            await progress(13)
            if (browser.browserType().name() === 'chromium') {
                await page.emulateMedia({ forcedColors: 'active' })
                const colors = await sending.evaluate(node => ({
                    active: matchMedia('(forced-colors: active)').matches,
                    line: getComputedStyle(node).outlineStyle,
                    receipt: getComputedStyle(node.previousElementSibling.querySelector('i')).backgroundColor,
                    pending: getComputedStyle(node, '::after').backgroundColor
                }))
                assert.equal(colors.active, true)
                assert.equal(colors.line, 'dashed')
                assert.notEqual(colors.pending, colors.receipt)
                await page.emulateMedia({ forcedColors: 'none' })
            }
            await click('Wstrzymaj')
            await button('Wznów wysyłkę').waitFor({ timeout: 5000 })
            assert.equal(await sending.count(), 0)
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
        await checkMeter(1, 7, [3, 3, 1], [0, 0, 1])
        await inspect(320)
        await checkMeter(1, 7, [3, 3, 1], [0, 0, 1])
        const choices = page.locator('.parts button')
        await choices.first().click()
        await progress(57.1)
        await checkMeter(4, 7, [3, 3, 1], [3, 0, 1])
        await page.emulateMedia({ colorScheme: 'dark' })
        await inspect(390)
        await checkMeter(4, 7, [3, 3, 1], [3, 0, 1])
        await click('Odbierz resztę')
        await progress(100)
        await checkMeter(7, 7, [3, 3, 1])
        await page.emulateMedia({ colorScheme: 'light' })

        // The last group holds two full parts and one short part.
        const total = page.getByLabel('Rozmiar pliku w B')
        await total.fill('97')
        await progress(0)
        await click('Odbierz ostatnią')
        await progress(1)
        const grouped = [...Array(15).fill(6), 7]
        await checkMeter(1, 97, grouped, [...Array(15).fill(0), 1])
        await click('Odbierz resztę')
        await progress(100)
        await checkMeter(97, 97, grouped)

        // Two bytes can be enough to distinguish a complete file from
        // the rounded size of a partial one. Selecting it must not upload it.
        await click('Przywróć przykład')
        const beforeChoosing = calls.length
        await page.getByLabel('Użyj rozmiaru z dysku').setInputFiles({
            name: 'local.bin', mimeType: 'application/octet-stream', buffer: Buffer.alloc(8388610)
        })
        await page.getByText('Ostatnia część ma 2 B.', { exact: false }).waitFor()
        await page.locator('.disk input:focus').waitFor({ state: 'attached' })
        await click('Odbierz ostatnią')
        await page.getByText('<0,1%', { exact: true }).waitFor()
        await checkMeter(2, 8388610, [4194304, 4194304, 2], [0, 0, 2])
        await choices.first().click()
        await progress(50)
        await checkMeter(4194306, 8388610, [4194304, 4194304, 2], [4194304, 0, 2])
        await page.getByLabel('Użyj rozmiaru z dysku').setInputFiles({
            name: 'local.bin', mimeType: 'application/octet-stream', buffer: Buffer.alloc(8388610)
        })
        await progress(0)
        await page.locator('.disk input:focus').waitFor({ state: 'attached' })
        await choices.first().click()
        await progress(50)
        await choices.nth(1).click()
        await progress(99.9)
        await page.getByText('>99,9%', { exact: true }).waitFor()
        await checkMeter(8388608, 8388610, [4194304, 4194304, 2], [4194304, 4194304, 0])
        assert.match((await page.locator('.meter-legend').innerText()).replace(/\s/g, ''), /8388608z8388610B/)
        await inspect(320)
        assert.equal(calls.length, beforeChoosing)
        await click('Odbierz resztę')
        await progress(100)
        await checkMeter(8388610, 8388610, [4194304, 4194304, 2])

        const part = page.getByLabel('Rozmiar części w B')
        await total.fill('1048576')
        await part.fill('1048575')
        await choices.first().click()
        await progress(99.9)
        assert.match((await page.locator('.meter-legend').innerText()).replace(/\s/g, ''), /1048575z1048576B/)
        await checkMeter(1048575, 1048576, [1048575, 1], [1048575, 0])

        await total.fill('1048575')
        await click('Odbierz resztę')
        await progress(100)
        assert.match(await page.locator('.meter-legend').innerText(), /1 MiB z 1 MiB/)

        await total.fill('10737418240')
        await part.fill('4194304')
        await click('Odbierz ostatnią')
        await page.getByText('<0,1%', { exact: true }).waitFor()
        await checkMeter(4194304, 10737418240, Array(16).fill(671088640), [...Array(15).fill(0), 4194304])

        await total.fill('9223372036854775807')
        await part.fill('9223372036854775806')
        await click('Odbierz ostatnią')
        await page.getByText('<0,1%', { exact: true }).waitFor()
        await checkMeter(1n, 9223372036854775807n, [9223372036854775806n, 1n], [0n, 1n])
        await inspect(320)
        await click('Odbierz resztę')
        await progress(100)
        assert.match(await page.locator('.meter-legend').innerText(), /8 EiB/)
        await total.fill('16384')
        await part.fill('1')
        await click('Odbierz resztę')
        await progress(100)
        await checkMeter(16384, 16384, Array(16).fill(1024))
        await total.fill('16385')
        await page.getByRole('alert').filter({ hasText: '16384' }).waitFor()
        await part.fill('0')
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
