import { cp, mkdir, readFile, rm } from 'node:fs/promises';
import { resolve, join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { git, credentials, identity } from './git.mjs';
export async function distribute({ source, directory, remote, env = process.env }) {
  await mkdir(directory, { recursive: true });
  await git(directory, ['init'], { env });
  await git(directory, ['remote', 'add', 'origin', remote], { env });
  await identity(directory, env);
  await git(directory, ['fetch', '--no-tags', '--filter=blob:none', 'origin', '+refs/heads/main:refs/remotes/origin/main'], { env });
  await git(directory, ['checkout', '-b', 'main', 'origin/main'], { env });
  const destination = join(directory, 'sitemap');
  // Fixed child of our new temporary checkout, not a user-provided deletion target.
  await rm(destination, { recursive: true, force: true });
  await cp(join(source, 'sitemap'), destination, { recursive: true });
  await git(directory, ['add', '-A', '--', 'sitemap'], { env });
  const changed = await git(directory, ['diff', '--cached', '--name-only'], { env, capture: true });
  if (!changed) { console.log('Sitemap unchanged; no push'); return false; }
  await git(directory, ['commit', '-m', 'Update sitemap'], { env });
  await git(directory, ['push', 'origin', 'HEAD:refs/heads/main'], { env });
  return true;
}
async function main() {
  const source = process.env.GITHUB_WORKSPACE;
  const owner = process.env.GITHUB_REPOSITORY_OWNER;
  if (process.env.GITHUB_REPOSITORY !== `${owner}/web-0`) throw new Error('Distribution is only supported in web-0');
  const config = JSON.parse(await readFile(join(source, 'config.json'), 'utf8'));
  const env = credentials(process.env.REPORT_TOKEN);
  await identity(source, env);
  await git(source, ['add', '-A', '--', 'sitemap'], { env });
  const changed = await git(source, ['diff', '--cached', '--name-only'], { env, capture: true });
  if (changed) {
    await git(source, ['commit', '-m', 'Refresh sitemap snapshot'], { env });
    await git(source, ['push', 'origin', 'HEAD:refs/heads/main'], { env });
  }
  for (let n = 1; n <= config.repositories; n++) {
    console.log(`Distributing sitemap to web-${n}`);
    await distribute({ source, directory: join(process.env.RUNNER_TEMP, `web-${n}`), remote: `https://github.com/${owner}/web-${n}.git`, env });
  }
}
if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href)
  main().catch(error => { console.error(error.message); process.exitCode = 1; });
