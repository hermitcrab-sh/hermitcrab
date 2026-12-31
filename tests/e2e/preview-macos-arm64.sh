#!/bin/bash
# On Apple Silicon, run the workflow's shell steps with the real SDK and a stub gh.
# Requires Ruby (for YAML), Xcode command line tools and the SDK in global.json.
set -euo pipefail
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export RUNNER_TEMP="$work" GITHUB_STEP_SUMMARY="$work/summary"
export GITHUB_RUN_ID=53004895097 GITHUB_SHA=0123456789012345678901234567890123456789
export GH_REPO=example/hermitcrab GH_TOKEN=unused

# YAML 1.1 readers parse the key "on" as true.
ruby -ryaml -rshellwords - "$work" <<'RUBY'
workflow = YAML.load_file(".github/workflows/preview-macos-arm64.yml")
abort unless (workflow["on"] || workflow[true]) == {"workflow_dispatch" => nil}
abort unless workflow["permissions"] == {"contents" => "read"}
jobs = workflow.fetch("jobs")
abort unless jobs.keys.sort == %w[build publish]
build, publish = jobs.values_at("build", "publish")
abort unless build["runs-on"] == "macos-latest" && !build.key?("permissions")
abort unless publish["needs"] == "build" && publish["permissions"] == {"contents" => "write"}
release = publish.fetch("steps").find { |step| step["run"]&.include?("gh release create") }
env = release.fetch("env")
abort "Unexpected GH_TOKEN on release step" unless env["GH_TOKEN"] == '${{ github.token }}'
abort "Unexpected GH_REPO on release step" unless env["GH_REPO"] == '${{ github.repository }}'
jobs.each do |name, job|
  File.open(File.join(ARGV.first, name), "w") do |file|
    job.fetch("env", {}).each { |key, value| file.puts "export #{key}=#{Shellwords.escape(value)}" }
    job.fetch("steps").each { |step| file.puts step["run"] if step["run"] }
  end
end
RUBY

# Let the SDK selected by global.json resolve its own targets, even inside an IDE.
unset MSBuildSDKsPath
bash -eo pipefail "$work/build"
cd "$work"
tar -xzf dist/hermitcrab-osx-arm64.tar.gz
cmp LICENSE "$OLDPWD/LICENSE"
version=$(./hermitcrab --version)
if [[ $version != "hermitcrab "*"-preview.macos-arm64.$GITHUB_RUN_ID" ]]; then
    echo "FAIL: unexpected Apple Silicon preview version: $version" >&2
    exit 1
fi

cat > gh <<'STUB'
#!/bin/bash
echo "$*" >> "$RUNNER_TEMP/calls"
echo https://example.org/preview
STUB
chmod +x gh
export PATH="$work:$PATH"
bash -eo pipefail publish
tag="macos-arm64-preview-$GITHUB_RUN_ID"
diff -u - calls <<CALLS
api repos/$GH_REPO/git/refs -f ref=refs/tags/$tag -f sha=$GITHUB_SHA
release create $tag hermitcrab-osx-arm64.tar.gz SHA256SUMS --verify-tag --prerelease --latest=false --title Apple Silicon preview $GITHUB_RUN_ID --notes HermitCrab for Apple Silicon only, built from $GITHUB_SHA.
CALLS
grep -F 'https://example.org/preview' summary

: > calls
echo damage >> dist/hermitcrab-osx-arm64.tar.gz
if bash -eo pipefail publish || [ -s calls ]; then
    echo 'FAIL: damaged archive reached publication'
    exit 1
fi
echo 'PASS: Apple Silicon preview and damaged archive rejection'
