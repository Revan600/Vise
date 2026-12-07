import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');

const PLATFORMS = [
  { name: '@revan600/vise-win32-x64', dir: 'vise-win32-x64', artifact: 'vise-win32-x64', exe: 'vise.exe', os: 'win32', cpu: 'x64' },
  { name: '@revan600/vise-linux-x64', dir: 'vise-linux-x64', artifact: 'vise-linux-x64', exe: 'vise', os: 'linux', cpu: 'x64' },
  { name: '@revan600/vise-darwin-arm64', dir: 'vise-darwin-arm64', artifact: 'vise-darwin-arm64', exe: 'vise', os: 'darwin', cpu: 'arm64' },
];

const args = process.argv.slice(2);
const bootstrap = args.includes('--bootstrap');
const positional = args.filter((a) => a !== '--bootstrap');

if ((!bootstrap && positional.length !== 3) || (bootstrap && positional.length !== 2)) {
  console.error('Usage:');
  console.error('  node npm/stage.mjs <version> <artifactsDir> <outDir>');
  console.error('  node npm/stage.mjs --bootstrap <version> <outDir>');
  process.exit(2);
}

const version = positional[0].replace(/^v/, '');
const artifactsDir = bootstrap ? null : path.resolve(positional[1]);
const outDir = path.resolve(bootstrap ? positional[1] : positional[2]);

fs.rmSync(outDir, { recursive: true, force: true });
fs.mkdirSync(outDir, { recursive: true });

const license = fs.readFileSync(path.join(repoRoot, 'LICENSE'), 'utf8');
const cliPkgTemplate = JSON.parse(fs.readFileSync(path.join(repoRoot, 'npm', 'vise-cli', 'package.json'), 'utf8'));

for (const p of PLATFORMS) {
  const dir = path.join(outDir, p.dir);
  const binDir = path.join(dir, 'bin');
  fs.mkdirSync(binDir, { recursive: true });

  const pkg = {
    name: p.name,
    version,
    description: `Prebuilt ${p.os}-${p.cpu} Native AOT binary for vise-cli.`,
    license: cliPkgTemplate.license,
    repository: cliPkgTemplate.repository,
    homepage: cliPkgTemplate.homepage,
    bugs: cliPkgTemplate.bugs,
    os: [p.os],
    cpu: [p.cpu],
    files: ['bin/*'],
  };
  writeJson(path.join(dir, 'package.json'), pkg);
  fs.writeFileSync(path.join(dir, 'LICENSE'), license, 'utf8');
  fs.writeFileSync(path.join(dir, 'README.md'), `# ${p.name}\n\nPlatform binary package for \`vise-cli\`. Install \`vise-cli\` instead.\n`, 'utf8');

  const dest = path.join(binDir, p.exe);
  if (bootstrap) {
    fs.writeFileSync(dest, '', 'utf8');
  } else {
    const src = path.join(artifactsDir, p.artifact, p.exe);
    if (!fs.existsSync(src)) {
      console.error(`Missing binary artifact: ${src}`);
      process.exit(1);
    }
    fs.copyFileSync(src, dest);
    if (p.os !== 'win32') {
      fs.chmodSync(dest, 0o755);
    }
  }
}

// Stage vise-cli meta-package
const cliDir = path.join(outDir, 'vise-cli');
fs.mkdirSync(path.join(cliDir, 'bin'), { recursive: true });
const cliPkg = {
  ...cliPkgTemplate,
  version,
  optionalDependencies: Object.fromEntries(PLATFORMS.map((p) => [p.name, version])),
};
writeJson(path.join(cliDir, 'package.json'), cliPkg);
fs.copyFileSync(path.join(repoRoot, 'npm', 'vise-cli', 'bin', 'vise.js'), path.join(cliDir, 'bin', 'vise.js'));
fs.chmodSync(path.join(cliDir, 'bin', 'vise.js'), 0o755);
fs.writeFileSync(path.join(cliDir, 'LICENSE'), license, 'utf8');
fs.copyFileSync(path.join(repoRoot, 'README.md'), path.join(cliDir, 'README.md'));

// Stage vise-dashboard
const dashSrc = path.join(repoRoot, 'dashboard');
const dashDir = path.join(outDir, 'vise-dashboard');
fs.mkdirSync(dashDir, { recursive: true });
const dashPkg = JSON.parse(fs.readFileSync(path.join(dashSrc, 'package.json'), 'utf8'));
dashPkg.version = version;
writeJson(path.join(dashDir, 'package.json'), dashPkg);
fs.writeFileSync(path.join(dashDir, 'LICENSE'), license, 'utf8');
fs.copyFileSync(path.join(dashSrc, 'README.md'), path.join(dashDir, 'README.md'));
fs.cpSync(path.join(dashSrc, 'static'), path.join(dashDir, 'static'), { recursive: true });
if (fs.existsSync(path.join(dashSrc, 'dist'))) {
  fs.cpSync(path.join(dashSrc, 'dist'), path.join(dashDir, 'dist'), {
    recursive: true,
    filter: (s) => !s.includes(`${path.sep}test`) && !s.endsWith('.test.js'),
  });
} else if (!bootstrap) {
  console.error(`Missing built dashboard/dist; run 'npm run build' in dashboard/ first.`);
  process.exit(1);
} else {
  fs.mkdirSync(path.join(dashDir, 'dist'), { recursive: true });
  fs.writeFileSync(path.join(dashDir, 'dist', 'cli.js'), '#!/usr/bin/env node\nconsole.error("placeholder");process.exit(1);\n', 'utf8');
}

console.log(`Staged ${PLATFORMS.length + 2} packages at version ${version} in ${outDir}`);

function writeJson(file, value) {
  fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n', 'utf8');
}
