// The site's one config: every origin, link and download name the pages use comes from here.

// Where the site is served. The domain isn't decided, so this is a placeholder: change it here, or set SITE_ORIGIN
// in Netlify's environment. It's what the one-line install command names, so it must be the site's real address.
const origin = (process.env.SITE_ORIGIN || "https://hermitcrab.sh").replace(/\/+$/, "");

// The GitHub repository. Releases, source and issue links are all built from it. Until the repo is public these
// links won't resolve; nothing else needs changing when it is.
const repoUrl = "https://github.com/hermitcrab-sh/hermitcrab";

// Release assets, as the release workflow publishes them on every GitHub release.
const download = (name) => `${repoUrl}/releases/latest/download/${name}`;

export default {
  name: "HermitCrab",
  origin,
  description:
    "A terminal app that shows whether a machine matches its spec, and fixes what has drifted, through chezmoi, Homebrew and WinGet.",

  repoUrl,
  releasesUrl: `${repoUrl}/releases`,
  issuesUrl: `${repoUrl}/issues`,

  // The repo's LICENSE, named in the footer; null leaves the footer without one.
  license: "MIT",

  install: {
    // The repo's install/install.sh, copied to /install.sh at build time (eleventy.config.js).
    command: `curl -fsSL ${origin}/install.sh | sh`,
    scriptUrl: `${origin}/install.sh`,
  },
  installWindows: {
    // The repo's install/install.ps1, copied to /install.ps1 at build time.
    command: `irm ${origin}/install.ps1 | iex`,
    scriptUrl: `${origin}/install.ps1`,
  },

  downloads: [
    { label: "macOS, Apple silicon", os: "macos", arch: "arm64", name: "hermitcrab-osx-arm64.tar.gz", url: download("hermitcrab-osx-arm64.tar.gz") },
    { label: "macOS, Intel", os: "macos", arch: "x64", name: "hermitcrab-osx-x64.tar.gz", url: download("hermitcrab-osx-x64.tar.gz") },
    { label: "Windows, x64", os: "windows", arch: "x64", name: "hermitcrab-win-x64.zip", url: download("hermitcrab-win-x64.zip") },
    { label: "Windows, Arm64", os: "windows", arch: "arm64", name: "hermitcrab-win-arm64.zip", url: download("hermitcrab-win-arm64.zip") },
  ],
  checksums: { name: "SHA256SUMS", url: download("SHA256SUMS") },

  // Set to true once the repo is public: it already restores from nuget.org alone. Until then the build-from-source
  // steps carry a note saying the source isn't public yet.
  buildFromSourceReady: false,
};
