// Opt-in integration test for the installed DSH CLI. Only synthetic data and loopback traffic.
const { createServer } = require('node:http')
const { spawn } = require('node:child_process')
const { resolve } = require('node:path')
const assert = require('node:assert/strict')
const tools = ['mcp__mingcleanup__inventory', 'mcp__mingcleanup__inspect']
let calls = 0
let failed = false
const server = createServer(async (req, res) => {
  try {
    let body = ''
    for await (const chunk of req) body += chunk
    const request = JSON.parse(body)
    assert.equal(request.stream, true)
    assert.deepEqual(request.tools.map(t => t.name).sort(), [...tools].sort())
    const n = calls++
    assert(n < 3)
    const results = request.messages.flatMap(m => Array.isArray(m.content) ? m.content : []).filter(b => b.type === 'tool_result')
    assert.equal(results.length, n)
    const read = index => {
      const payload = results[index].content
      const text = typeof payload === 'string' ? payload : payload.find(x => x.type === 'text').text
      assert(!text.includes('demo') && !text.includes('preview.png'))
      return JSON.parse(text)
    }
    let delta
    if (n < 2) {
      delta = { type: 'input_json_delta', partial_json: '{}' }
    } else {
      const { scan, total } = read(0)
      const { files } = read(1)
      assert.equal(total, 5)
      assert.equal(files.length, 5)
      const items = files.map(f => ({ id: f.id, count: 1, tier: 'keep', title: '保留', reason: '供后续核对', check: '查看原件' }))
      delta = { type: 'text_delta', text: JSON.stringify({ scan, items }) }
    }
    res.writeHead(200, { 'content-type': 'text/event-stream' })
    const send = (type, data) => res.write('event: ' + type + '\ndata: ' + JSON.stringify({ type, ...data }) + '\n\n')
    send('message_start', { message: { id: 'msg_' + n, role: 'assistant', type: 'message', content: [], model: request.model,
      stop_reason: null, stop_sequence: null, usage: { input_tokens: 8, output_tokens: 0 } } })
    send('content_block_start', { index: 0, content_block: n < 2
      ? { type: 'tool_use', id: 'toolu_' + n, name: tools[n], input: {} } : { type: 'text', text: '' } })
    send('content_block_delta', { index: 0, delta })
    send('content_block_stop', { index: 0 })
    send('message_delta', { delta: { stop_reason: n < 2 ? 'tool_use' : 'end_turn', stop_sequence: null }, usage: { output_tokens: 3 } })
    send('message_stop', {})
    res.end()
  } catch (error) {
    console.error(error.message)
    failed = true
    res.writeHead(400)
    res.end()
  }
})
server.listen(0, '127.0.0.1', () => {
  const configuration = process.argv[2] === 'Release' ? 'Release' : 'Debug'
  const dll = resolve(__dirname, '../Services/bin/' + configuration + '/net10.0-windows/MingCleanUp.Tests.dll')
  const child = spawn('dotnet.exe', [dll, '--dsh-loopback', 'http://127.0.0.1:' + server.address().port + '/anthropic'],
    { stdio: 'inherit', windowsHide: true })
  child.on('exit', code => {
    server.close()
    if (failed || calls !== 3 || code !== 0) process.exitCode = 1
    else console.log('PASS    DSH CLI with two read-only MCP tools and synthetic loopback responses')
  })
})
