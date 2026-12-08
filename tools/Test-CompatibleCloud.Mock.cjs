const assert = require('node:assert/strict');
const http = require('node:http');
const path = require('node:path');
const { spawn } = require('node:child_process');

const script = path.join(__dirname, 'Test-CompatibleCloud.ps1');
const fakeKey = 'local-fixture-key';
const cases = new Map([
    ['success', null],
    ['authentication', 'AuthenticationFailed'],
    ['unsupported vision', 'VisionUnsupported'],
    ['rate limit', 'RateLimited'],
    ['timeout', 'Timeout'],
    ['invalid response', 'InvalidResponse'],
    ['redirect', 'RedirectRejected'],
    ['invalid report source', 'InvalidResponse'],
]);

async function verify(scenario, expectedError) {
    const categories = ['Work', 'Study', 'Life', 'Unknown'];
    const seenImages = new Set();
    let reportCalls = 0;
    const unexpected = [];
    const server = http.createServer(async (req, res) => {
        try {
            assert.equal(req.url, '/v1/chat/completions');
            assert.equal(req.method, 'POST');
            assert.equal(req.headers.authorization, `Bearer ${fakeKey}`);
            let raw = '';
            req.setEncoding('utf8');
            for await (const chunk of req) raw += chunk;
            const request = JSON.parse(raw);
            assert.equal(request.stream, false);
            const jsonObjectMode = scenario === 'invalid report source';
            assert.equal(request.response_format.type, jsonObjectMode ? 'json_object' : 'json_schema');
            if (!jsonObjectMode) assert.equal(request.response_format.json_schema.strict, true);
            const content = request.messages[0].content;
            assert.equal(content[0].type, 'text');
            if (jsonObjectMode) {
                assert.match(content[0].text, /JSON Schema:/);
                assert.equal(request.max_tokens, 512);
                assert.equal(request.enable_thinking, false);
            }
            let result;
            if (request.model === 'fixture-vision') {
                assert.equal(content[1].type, 'image_url');
                const image = content[1].image_url.url;
                assert.ok(image.startsWith('data:image/png;base64,'));
                const png = Buffer.from(image.split(',')[1], 'base64');
                assert.equal(png.readUInt32BE(16), 1024);
                assert.equal(png.readUInt32BE(20), 576);
                const category = categories[seenImages.size];
                seenImages.add(image);
                switch (scenario) {
                    case 'authentication': return send(401, {error: {message: fakeKey}});
                    case 'unsupported vision': return send(400, {error: {code: 'image_not_supported'}});
                    case 'rate limit': return send(429, {error: {code: 'rate_limit_exceeded'}});
                    case 'timeout': return;
                    case 'invalid response': return send(200, {choices: [{finish_reason: 'stop', message: {content: '{}'}}]});
                    case 'redirect':
                        res.writeHead(307, {location: '/unexpected'});
                        return res.end();
                }
                result = {category, summary: '合成活动'};
            } else {
                assert.equal(request.model, 'fixture-text');
                assert.equal(content.length, 1);
                assert.ok(['A1', 'A2', 'A3'].every(id => content[0].text.includes(id)));
                reportCalls++;
                result = {
                    title: '示例日报',
                    items: [{text: '查看了记录', source_ids: jsonObjectMode ? ['A9'] : ['A1', 'A2', 'A3']}]
                };
            }
            send(200, {
                choices: [{finish_reason: 'stop', message: {content: JSON.stringify(result)}}],
                usage: {prompt_tokens: 100, completion_tokens: 20, prompt_tokens_details: {cached_tokens: 12}},
            });
        } catch (error) {
            unexpected.push(error);
            send(500, {});
        }

        function send(status, body) {
            res.writeHead(status, {'content-type': 'application/json'});
            res.end(JSON.stringify(body));
        }
    });

    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    try {
        const outputs = await runProbe(server.address().port, scenario);
        const result = JSON.parse(outputs.stdout);
        assert.deepEqual(unexpected, []);
        assert.equal(reportCalls, 1, 'the text path should be tested independently');
        assert.equal(outputs.stdout.includes(fakeKey) || outputs.stderr.includes(fakeKey), false);
        if (scenario === 'invalid report source') {
            assert.equal(result.ReportPassed, false);
            assert.match(result.Report.Error, new RegExp(expectedError));
        } else {
            assert.equal(result.ReportPassed, true);
            if (expectedError) {
                assert.match(result.Visual[0].Error, new RegExp(expectedError));
                assert.equal(seenImages.size, 1);
            } else {
                assert.equal(result.Visual.filter(item => item.Passed).length, 4);
                assert.equal(seenImages.size, 4);
                assert.equal(result.Visual[0].Result.InputTokens, 100);
                assert.equal(result.Visual[0].Result.CachedInputTokens, 12);
            }
        }
        assert.equal(outputs.code, expectedError ? 1 : 0);
        console.log(`PASS ${scenario}`);
    } finally {
        server.closeAllConnections();
        await new Promise(resolve => server.close(resolve));
    }
}

function runProbe(port, scenario) {
    return new Promise((resolve, reject) => {
        const args = ['-NoProfile', '-File', script, '-BaseUrl', `http://127.0.0.1:${port}/v1`,
            '-VisionModel', 'fixture-vision', '-TextModel', 'fixture-text', '-AllowLoopback',
            '-TimeoutSeconds', scenario === 'timeout' ? '1' : '15'];
        if (scenario === 'invalid report source') args.push('-JsonMode', 'JsonObject', '-MaxTokens', '512', '-DisableThinking');
        const child = spawn('pwsh', args, {
            windowsHide: true,
            env: {...process.env, TIMETRACE_CLOUD_API_KEY: fakeKey},
        });
        let stdout = '';
        let stderr = '';
        child.stdout.setEncoding('utf8').on('data', text => stdout += text);
        child.stderr.setEncoding('utf8').on('data', text => stderr += text);
        child.once('error', reject);
        child.once('close', code => resolve({code, stdout, stderr}));
    });
}

Promise.all([...cases].map(([scenario, expected]) => verify(scenario, expected))).catch(error => {
    console.error(error.message);
    process.exitCode = 1;
});
