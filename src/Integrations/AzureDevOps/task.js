// Every Azure Pipelines task of the extension: puts the CI program for this agent on disk, verified against the digest
// its release recorded, and runs its command with the task's inputs. It does what ../fetch-ci.sh and
// publish-artifact.yml do together, in Node, because a task runs in the agent's own Node and a Windows agent need not
// have bash.
//
// An extension's task can load only what is in its own folder, so the build writes this file as index.js beside each
// task.json (../build-marketplace-packages.sh).
//
// No packages, not even azure-pipelines-task-lib: Node has fetch and SHA-256, the agent passes each input as
// INPUT_<NAME>, and logging commands are lines on stdout. So the extension carries no node_modules to keep patched.
//
// The release is the task's own version: the build writes the platform's number into task.json, so the task always runs the program of the release it came with.
'use strict';

const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { spawn } = require('node:child_process');

const task = require('./task.json');

/** The program's command for each task, by the name in its task.json. */
const commands = {
  LembosPublishArtifact: 'publish-artifact',
  LembosRefreshDocumentation: 'refresh-documentation',
};

class Failure extends Error {}

// clientId is LEMBOS_CLIENT_ID: the program's rule for its inputs, with a word break where the GitHub Action has
// a dash. The platform's tests run this against task.json and hold every input to it.
function variableFor(input) {
  return `LEMBOS_${input.replace(/(?<=[a-z0-9])(?=[A-Z])/g, '_').toUpperCase()}`;
}

// The agent expands a macro in an input's value, but one naming a variable the pipeline does not define is passed
// on as written. A variable group left unlinked would hand the program "$(LEMBOS_CLIENT_ID)" as a client id, refused
// at Identity as invalid_client; empty, it is named as missing.
function inputValue(environment, input) {
  const value = (environment[`INPUT_${input.toUpperCase()}`] ?? '').trim();
  return /^\$\(.*\)$/.test(value) ? '' : value;
}

/** The program's environment: the agent's, without the task's own inputs, and with each input under its name. */
function programEnvironment(environment) {
  const result = {};
  for (const [name, value] of Object.entries(environment)) {
    // The private key arrives as an input too, and the program is given it once, under its own name.
    if (!/^(INPUT|SECRET|ENDPOINT_AUTH)_/.test(name)) result[name] = value;
  }

  for (const input of task.inputs) result[variableFor(input.name)] = inputValue(environment, input.name);

  // Azure Repos puts the organisation in Build.Repository.Uri as a user name (https://org@dev.azure.com/…), which is
  // a way to sign in rather than part of the repository's address; and a project's name may hold spaces, which a URL
  // may not.
  const provenance = {
    LEMBOS_SOURCE_REPOSITORY: (environment.BUILD_REPOSITORY_URI ?? '').replace(/^(https?:\/\/)[^/@]+@/, '$1'),
    LEMBOS_SOURCE_COMMIT: environment.BUILD_SOURCEVERSION ?? '',
    LEMBOS_SOURCE_REF: environment.BUILD_SOURCEBRANCH ?? '',
    LEMBOS_BUILD_REF: environment.BUILD_BUILDID
      ? `${environment.SYSTEM_COLLECTIONURI ?? ''}${environment.SYSTEM_TEAMPROJECT ?? ''}/_build/results?buildId=${environment.BUILD_BUILDID}`
        .replaceAll(' ', '%20')
      : ''
  };
  // A classic release pipeline is not a build: it has no Build.Repository.Uri, and only a linked build artifact
  // gives it a commit and a branch. Where Azure gives a value the run's own wins; where it gives none, a variable
  // the pipeline set under the program's name is kept.
  for (const [name, value] of Object.entries(provenance)) result[name] = value || (environment[name] ?? '');
  return result;
}

/** The file release.yml publishes for this agent's platform. */
function programFile(platform, arch) {
  const system = { linux: 'linux', win32: 'win' }[platform];
  const cpu = { x64: 'x64', arm64: 'arm64' }[arch];
  if (!system || !cpu) {
    throw new Failure(`The program runs on Linux and Windows, x64 or ARM64; this agent is ${platform}/${arch}.`);
  }
  return `lembos-ci-${system}-${cpu}${system === 'win' ? '.exe' : ''}`;
}

function taskVersion() {
  const { Major, Minor, Patch } = task.version;
  const version = `${Major}.${Minor}.${Patch}`;
  if (version === '0.0.0') {
    throw new Failure('This task was not built by a platform release, so it names no published program.');
  }
  return version;
}

// A pull token, by the registry's own challenge: whatever realm and service it names, so a mirror that is not GHCR
// works the same way, and a registry that asks for nothing gets nothing.
async function bearer(registry, repository, registryToken) {
  const probe = await fetch(`${registry}/v2/`);
  const challenge = probe.headers.get('www-authenticate') ?? '';
  if (!/^bearer/i.test(challenge)) return '';

  const realm = /realm="([^"]+)"/.exec(challenge)?.[1];
  const service = /service="([^"]+)"/.exec(challenge)?.[1] ?? '';
  if (!realm) return '';

  const url = `${realm}?service=${encodeURIComponent(service)}&scope=repository:${repository}:pull`;
  const attempts = registryToken
    ? [{ Authorization: `Basic ${Buffer.from(`token:${registryToken}`).toString('base64')}` }, {}]
    : [{}];
  for (const headers of attempts) {
    const answer = await fetch(url, { headers });
    if (answer.ok) {
      const body = await answer.json();
      return body.token ?? body.access_token ?? '';
    }
  }
  return '';
}

// Redirects are followed by hand, to the blob store without the registry's token: the token is for the registry,
// and a store that is given one it did not issue may refuse the request.
async function download(url, headers) {
  let next = url;
  let sent = headers;
  for (let hop = 0; hop < 5; hop++) {
    const response = await fetch(next, { headers: sent, redirect: 'manual' });
    const location = response.headers.get('location');
    if (response.status >= 300 && response.status < 400 && location) {
      const target = new URL(location, next);
      if (target.host !== new URL(next).host) sent = {};
      next = target.href;
      continue;
    }
    if (!response.ok) return null;
    return Buffer.from(await response.arrayBuffer());
  }
  return null;
}

function hashOf(bytes) {
  return `sha256:${crypto.createHash('sha256').update(bytes).digest('hex')}`;
}

/**
 * The program for this agent, downloaded and checked, or the copy an earlier step in the job kept: kept per version,
 * and used only once it hashes to the digest the release recorded.
 */
async function fetchProgram(environment, { version, platform, arch }) {
  const file = programFile(platform, arch);
  const registry = environment.LEMBOS_CI_REGISTRY || 'https://ghcr.io';
  const repository = environment.LEMBOS_CI_REPOSITORY || 'lembosproj/platform/ci';
  const artifact = `${registry.replace(/^[a-z]+:\/\//, '')}/${repository}:${version}`;

  const directory = path.join(
    environment.AGENT_TOOLSDIRECTORY || environment.AGENT_TEMPDIRECTORY || os.tmpdir(), 'lembos-ci', version);
  const target = path.join(directory, file);
  fs.mkdirSync(directory, { recursive: true });

  const token = await bearer(registry, repository, environment.LEMBOS_REGISTRY_TOKEN);
  const auth = token ? { Authorization: `Bearer ${token}` } : {};

  const manifest = await fetch(`${registry}/v2/${repository}/manifests/${version}`, {
    headers: { ...auth, Accept: 'application/vnd.oci.image.manifest.v1+json' },
  });
  if (manifest.status !== 200) {
    throw new Failure(`Could not read ${artifact} (HTTP ${manifest.status}). Release v${version} may predate the CI `
      + 'program, or the registry token cannot pull it.');
  }

  const layer = ((await manifest.json()).layers ?? [])
    .find(candidate => candidate.annotations?.['org.opencontainers.image.title'] === file);
  if (!layer) throw new Failure(`${artifact} carries no ${file}.`);

  if (fs.existsSync(target) && hashOf(fs.readFileSync(target)) === layer.digest) return target;

  const bytes = await download(`${registry}/v2/${repository}/blobs/${layer.digest}`, auth);
  if (!bytes) throw new Failure(`Could not download ${file} from ${artifact}.`);
  if (hashOf(bytes) !== layer.digest) {
    throw new Failure(`${file} from ${artifact} does not match its digest ${layer.digest}.`);
  }

  fs.writeFileSync(`${target}.part`, bytes, { mode: 0o755 });
  fs.renameSync(`${target}.part`, target);
  return target;
}

function run(program, environment) {
  return new Promise((resolve, reject) => {
    const child = spawn(program, [commands[task.name]], { env: environment, stdio: 'inherit' });
    child.on('error', reject);
    child.on('close', code => resolve(code ?? 1));
  });
}

// Azure decodes %0D and %0A in a logging command but not %25, as the program's own report notes.
function escape(value) {
  return value.replace(/\r/g, '%0D').replace(/\n/g, '%0A');
}

async function main() {
  try {
    const environment = programEnvironment(process.env);
    const program = await fetchProgram(environment, {
      version: taskVersion(),
      platform: process.platform,
      arch: process.arch,
    });

    const outputs = path.join(fs.mkdtempSync(path.join(environment.AGENT_TEMPDIRECTORY || os.tmpdir(), 'lembos-')), 'outputs');
    const code = await run(program, { ...environment, LEMBOS_OUTPUT: outputs });
    if (code !== 0) {
      // The program has already written why, as an error on the run's summary.
      console.log(`##vso[task.complete result=Failed;]The program exited with code ${code}.`);
      process.exitCode = 1;
      return;
    }

    // The program writes name=value; each becomes an output variable named as the task's inputs are, so
    // artifact-id is artifactId.
    for (const line of fs.existsSync(outputs) ? fs.readFileSync(outputs, 'utf8').split(/\r?\n/) : []) {
      const split = line.indexOf('=');
      if (split <= 0) continue;
      const name = line.slice(0, split).replace(/-([a-z])/g, (_, letter) => letter.toUpperCase());
      console.log(`##vso[task.setvariable variable=${name};isOutput=true]${escape(line.slice(split + 1))}`);
    }
  } catch (error) {
    const message = error instanceof Failure ? error.message : `The task failed: ${error.message}`;
    console.log(`##vso[task.logissue type=error]${escape(message)}`);
    console.log(`##vso[task.complete result=Failed;]${escape(message)}`);
    process.exitCode = 1;
  }
}

module.exports = { command: commands[task.name], variableFor, programEnvironment, programFile, fetchProgram };

if (require.main === module) main();
