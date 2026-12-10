import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { closeSync, openSync } from 'node:fs';
import { mkdtemp, readFile, realpath, rm } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { basename, dirname, join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const tempRoot = await realpath(tmpdir());
const scratch = await mkdtemp(join(tempRoot, 'bpe-e2e-'));
const children = new Map();
const token = randomUUID();
const dotnet = process.env.BPE_DOTNET ?? 'dotnet';
const restartServer = createServer();
let restarting = false;
let stopping = false;
let tests;

async function listen(server) {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  return server.address().port;
}
async function freePort() {
  const server = createServer();
  const port = await listen(server);
  await new Promise(resolve => server.close(resolve));
  return port;
}

async function stop(name) {
  const child = children.get(name);
  if (!child) return;
  children.delete(name);
  if (child.exitCode !== null || child.signalCode !== null) return;
  const exited = once(child, 'exit');
  child.kill();
  await exited;
}

async function start(name, spec) {
  if (stopping) throw new Error('Test stand is stopping');
  const log = openSync(join(scratch, name + '.log'), 'a');
  let child;
  try {
    child = spawn(spec.file, spec.args, {
      cwd: root, env: spec.env, stdio: ['ignore', log, log], windowsHide: true,
    });
  } finally { closeSync(log); }
  await once(child, 'spawn');
  children.set(name, child);
  const started = Date.now();
  while (Date.now() - started < 20_000) {
    if (child.exitCode !== null || child.signalCode !== null) break;
    try {
      const response = await fetch(spec.url + '/health', { signal: AbortSignal.timeout(1_500) });
      if (response.ok) return;
    } catch { /* Wait for the process to bind its port. */ }
    await delay(200);
  }
  throw new Error(`${name} did not become ready; see ${join(scratch, name + '.log')}`);
}

function interrupt() {
  stopping = true;
  tests?.kill();
}
process.on('SIGINT', interrupt);
process.on('SIGTERM', interrupt);

try {
  const restartPort = await listen(restartServer);
  const servicePort = await freePort();
  let apiPort = await freePort();
  while (apiPort === servicePort) apiPort = await freePort();
  let webPort = await freePort();
  while (webPort === apiPort || webPort === servicePort) webPort = await freePort();
  const local = port => `http://127.0.0.1:${port}`;
  const apiURL = local(apiPort), serviceURL = local(servicePort), webURL = local(webPort);
  const dotnetEnv = { ...process.env };
  if (process.env.BPE_LOCAL_DOTNET_STARTUP_HOOK)
    dotnetEnv.DOTNET_STARTUP_HOOKS = process.env.BPE_LOCAL_DOTNET_STARTUP_HOOK;
  const service = {
    file: dotnet, args: [join(root, 'demo/test-service/bin/Debug/net10.0/Demo.TestService.dll'), '--urls', serviceURL],
    url: serviceURL, env: { ...dotnetEnv, Demo__SqlitePath: join(scratch, 'service.db') },
  };
  const api = {
    file: dotnet, args: [join(root, 'src/ProcessEngine.Api/bin/Debug/net10.0/ProcessEngine.Api.dll'), '--urls', apiURL],
    url: apiURL, env: { ...dotnetEnv, Store__Mode: 'Sqlite', Store__SqlitePath: join(scratch, 'processes.db'),
      Integrations__ValidationBaseUrl: serviceURL, Integrations__EventsBaseUrl: serviceURL,
      BPE__DemoFailValidation: 'false' },
  };
  restartServer.on('request', async (request, response) => {
    const name = request.url?.slice(1);
    if (request.method !== 'POST' || request.headers.authorization !== `Bearer ${token}` ||
        (name !== 'api' && name !== 'test-service')) {
      response.writeHead(404).end();
      return;
    }
    if (stopping || restarting) { response.writeHead(409).end(); return; }
    restarting = true;
    try {
      await stop(name);
      await start(name, name === 'api' ? api : service);
      response.writeHead(204).end();
    } catch (error) {
      response.writeHead(500).end(error.message);
    } finally { restarting = false; }
  });
  await start('test-service', service);
  await start('api', api);
  await start('web', {
    file: process.execPath,
    args: [join(root, 'web/node_modules/vite/bin/vite.js'), 'preview', join(root, 'web'),
      '--host', '127.0.0.1', '--port', String(webPort), '--strictPort'],
    url: webURL, env: { ...process.env, API_PROXY_TARGET: apiURL },
  });
  console.log(`Isolated SQLite stand: ${scratch}`);
  const env = {
    ...process.env, BPE_E2E_ISOLATED: '1', BPE_STORE_MODE: 'Sqlite',
    BPE_API_URL: apiURL, BPE_DEMO_SERVICE_URL: serviceURL, BPE_WEB_URL: webURL,
    BPE_E2E_RESTART_URL: local(restartPort), BPE_E2E_RESTART_TOKEN: token,
  };
  delete env.BPE_RESTART_HOOK;
  const cli = fileURLToPath(new URL('./node_modules/@playwright/test/cli.js', import.meta.url));
  tests = spawn(process.execPath, [cli, 'test', ...process.argv.slice(2)], {
    cwd: fileURLToPath(new URL('.', import.meta.url)), env, stdio: 'inherit', windowsHide: true,
  });
  const [code] = await once(tests, 'exit');
  process.exitCode = code ?? (stopping ? 130 : 1);
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
} finally {
  stopping = true;
  await new Promise(resolve => restartServer.close(resolve));
  await Promise.all([...children.keys()].map(stop));
  if (process.exitCode) {
    for (const name of ['api', 'test-service', 'web']) {
      const log = await readFile(join(scratch, name + '.log'), 'utf8').catch(() => '');
      if (log) console.error(`--- ${name} (last lines) ---\n${log.trimEnd().split('\n').slice(-14).join('\n')}`);
    }
  }
  const target = await realpath(scratch);
  if (dirname(target) !== tempRoot || !basename(target).startsWith('bpe-e2e-'))
    throw new Error(`Refusing cleanup outside the test directory: ${target}`);
  await rm(target, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
  console.log('Removed isolated SQLite stand');
}
