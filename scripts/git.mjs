import { spawn } from 'node:child_process';
export function git(directory, args, { capture = false, env = process.env } = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn('git', args, { cwd: directory, env, stdio: ['ignore', capture ? 'pipe' : 'inherit', 'inherit'] });
    let output = '';
    child.stdout?.on('data', chunk => { output += chunk; });
    child.on('error', reject);
    child.on('close', code => code === 0 ? resolve(output.trim()) : reject(new Error(`git ${args[0]} failed (${code})`)));
  });
}
export function credentials(token) {
  if (!token) throw new Error('REPORT_TOKEN is required');
  return { ...process.env, GIT_TERMINAL_PROMPT: '0',
    GIT_CONFIG_COUNT: '1', GIT_CONFIG_KEY_0: 'http.https://github.com/.extraheader',
    GIT_CONFIG_VALUE_0: `AUTHORIZATION: basic ${Buffer.from(`x-access-token:${token}`).toString('base64')}` };
}
export async function identity(directory, env) {
  await git(directory, ['config', 'user.name', 'Report generator'], { env });
  await git(directory, ['config', 'user.email', 'reports@users.noreply.github.com'], { env });
}
