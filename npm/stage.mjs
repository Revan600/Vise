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
let only = 'all';
const positional = [];
for (let i = 0; i < args.length; i++) {
  if (args[i] === '--bootstrap') continue;
  if (args[i] === '--only' && i + 1 < args.length) {
    only = args[++i];
    continue;
  }
  positional.push(args[i]);
}

if (!['all', 'cli', 'dashboard'].includes(only)) {
  console.error(`Invalid --only value '${only}'; expected all, cli, or dashboard.`);
  process.exit(2);
}

const stageCli = only === 'all' || only === 'cli';
const stageDashboard = only === 'all' || only === 'dashboard';
const needArtifacts = !bootstrap && stageCli;

if ((needArtifacts && positional.length !== 3) || (!needArtifacts && positional.length !== 2 && positional.length !== 3)) {
  console.error('Usage:');
  console.error('  node npm/stage.mjs [--only all|cli|dashboard] <version> <artifactsDir> <outDir>');
  console.error('  node npm/stage.mjs --only dashboard <version> <outDir>');
  console.error('  node npm/stage.mjs --bootstrap [--only all|cli|dashboard] <version> <outDir>');
  process.exit(2);
}

const version = positional[0].replace(/^v/, '');
const artifactsDir = positional.length === 3 ? path.resolve(positional[1]) : null;
const outDir = path.resolve(positional[positional.length - 1]);

fs.rmSync(outDir, { recursive: true, force: true });
fs.mkdirSync(outDir, { recursive: true });

const license = fs.readFileSync(path.join(repoRoot, 'LICENSE'), 'utf8');
let staged = 0;

if (stageCli) {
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
    staged++;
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
  staged++;
}

if (stageDashboard) {
  const dashSrc = path.join(repoRoot, 'dashboard');
  const dashDir = path.join(outDir, 'vise-dashboard');
  fs.mkdirSync(dashDir, { recursive: true });
  const dashPkg = JSON.parse(fs.readFileSync(path.join(dashSrc, 'package.json'), 'utf8'));
  dashPkg.version = version;
  writeJson(path.join(dashDir, 'package.json'), dashPkg);
  fs.writeFileSync(path.join(dashDir, 'LICENSE'), license, 'utf8');
  fs.copyFileSync(path.join(dashSrc, 'README.md'), path.join(dashDir, 'README.md'));
  if (fs.existsSync(path.join(dashSrc, 'static', 'index.html'))) {
    fs.cpSync(path.join(dashSrc, 'static'), path.join(dashDir, 'static'), { recursive: true });
  } else if (!bootstrap) {
    console.error(`Missing built dashboard/static/index.html; run 'npm run build' in dashboard/ first.`);
    process.exit(1);
  } else {
    fs.mkdirSync(path.join(dashDir, 'static'), { recursive: true });
    fs.writeFileSync(path.join(dashDir, 'static', 'index.html'), '<!doctype html><title>Vise runs</title>\n', 'utf8');
  }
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
  staged++;
}

console.log(`Staged ${staged} package(s) (${only}) at version ${version} in ${outDir}`);

function writeJson(file, value) {
  fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n', 'utf8');
}
