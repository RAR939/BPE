import { spawn } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../../', import.meta.url));
const project = 'bpe-e2e-' + randomUUID().slice(0, 12);
const env = { ...process.env, COMPOSE_PROJECT_NAME: project,
  BPE_STORE_MODE: 'Sqlite', BPE_DEMO_FAIL_VALIDATION: 'false',
  BPE_API_PORT: '0', BPE_WEB_PORT: '0', BPE_DEMO_SERVICE_PORT: '0' };
delete env.BPE_RESTART_HOOK;
delete env.BPE_E2E_RESTART_URL;
delete env.BPE_E2E_RESTART_TOKEN;

let interrupted = false;
let active;
function interrupt() {
  interrupted = true;
  active?.kill();
}
process.on('SIGINT', interrupt);
process.on('SIGTERM', interrupt);

function run(file, args, { capture = false, ...options } = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(file, args, { cwd: root, env, ...options,
      stdio: capture ? ['ignore', 'pipe', 'inherit'] : 'inherit' });
    active = child;
    let stdout = '';
    if (capture) child.stdout.setEncoding('utf8').on('data', chunk => { stdout += chunk; });
    child.on('error', reject);
    child.on('close', (code, signal) => {
      active = undefined;
      if (code === 0 && !interrupted) resolve(stdout.trim());
      else reject(new Error(`${file} ${args.join(' ')} failed (${signal ?? code})`));
    });
  });
}

const compose = (args, options) => run('docker', ['compose', '-p', project, ...args], options);
async function urlFor(service, port) {
  const binding = await compose(['port', service, String(port)], { capture: true });
  const match = /^127\.0\.0\.1:(\d+)$/.exec(binding);
  if (!match || Number(match[1]) < 1) throw new Error(`Unexpected port for ${service}: ${binding}`);
  return 'http://' + binding;
}

try {
  await compose(['up', '--build', '--wait']);
  env.BPE_API_URL = await urlFor('api', 8080);
  env.BPE_WEB_URL = await urlFor('web', 5173);
  env.BPE_DEMO_SERVICE_URL = await urlFor('test-service', 8080);
  env.BPE_E2E_ISOLATED = '1';
  const playwright = fileURLToPath(new URL('./node_modules/@playwright/test/cli.js', import.meta.url));
  await run(process.execPath, [playwright, 'test', ...process.argv.slice(2)], {
    cwd: fileURLToPath(new URL('.', import.meta.url)),
  });
} catch (error) {
  console.error(error.message);
  process.exitCode = interrupted ? 130 : 1;
} finally {
  interrupted = false;
  try { await compose(['down', '--volumes', '--remove-orphans']); }
  catch (error) {
    console.error(`Could not clean test project ${project}: ${error.message}`);
    process.exitCode ||= 1;
  }
}
