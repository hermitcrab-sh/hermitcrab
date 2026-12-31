#!/bin/bash
# On Apple Silicon, check the workflow and build the archive for preview-release.sh.
# Requires Ruby (for YAML), Xcode command line tools and the SDK in global.json.
set -euo pipefail
cd "$(dirname "$0")/../.."
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
export RUNNER_TEMP="$work" GITHUB_OUTPUT="$work/output"
export GITHUB_RUN_ID=53004895097

# YAML 1.1 readers parse the key "on" as true.
ruby -ryaml -rshellwords - "$work" <<'RUBY'
workflow = YAML.load_file(".github/workflows/preview-macos-arm64.yml")
abort unless (workflow["on"] || workflow[true]) == {"workflow_dispatch" => nil}
abort unless workflow["permissions"] == {"contents" => "read"}
jobs = workflow.fetch("jobs")
abort unless jobs.keys.sort == %w[build publish]
build, publish = jobs.values_at("build", "publish")
abort unless build["runs-on"] == "macos-latest" && !build.key?("permissions")
abort unless publish["needs"] == "build" && publish["permissions"] == {"contents" => "write", "actions" => "read"}
abort unless publish["concurrency"] == {"group" => "release-preview", "cancel-in-progress" => false}
abort unless publish.dig("env", "PREVIEW_BUILD") == "macos-arm64"
abort unless publish.dig("env", "RUN_NUMBER") == '${{ github.run_number }}'
abort unless build.dig("outputs", "version") == '${{ steps.build.outputs.version }}'
abort unless build.fetch("steps").any? { |step| step["id"] == "build" && step["run"].include?("GITHUB_OUTPUT") }
steps = publish.fetch("steps")
carry = steps.find { |step| step["id"] == "carry" }
abort unless carry["run"] == ".github/scripts/carry-macos-assets.sh dist"
env = steps.find { |step| step["run"] == ".github/scripts/publish-preview.sh dist" }.fetch("env")
abort unless env["VERSION"] == '${{ needs.build.outputs.version }}'
abort unless env["CARRIED_FROM"] == '${{ steps.carry.outputs.from }}'
abort unless env["INTEL_FROM"] == '${{ steps.carry.outputs.intel }}'
abort unless [carry.dig("env", "GH_TOKEN"), env["GH_TOKEN"]].uniq == ['${{ github.token }}']
commands = publish.fetch("steps").map { |step| step["run"] }.compact
abort unless commands.take(3) == %w[carry-macos-assets check-release-assets publish-preview].map { |n| ".github/scripts/#{n}.sh dist" }
abort unless commands.length == 4 && commands.last.include?("releases/tag/preview")
abort unless build.fetch("steps").map { |step| step["run"] }.join.scan(/--runtime (\S+)/).flatten == ["osx-arm64"]
File.open(File.join(ARGV.first, "build"), "w") do |file|
  build.fetch("env").each { |key, value| file.puts "export #{key}=#{Shellwords.escape(value)}" }
  build.fetch("steps").each { |step| file.puts step["run"] if step["run"] }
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

grep -Fx "version=${version#hermitcrab }" "$GITHUB_OUTPUT"
(cd dist && shasum -a 256 hermitcrab-osx-arm64.tar.gz | cmp - SHA256SUMS.macos)
if [ -n "${1:-}" ]; then cp -R dist "$1"; fi
echo 'PASS: Apple Silicon preview workflow and archive'
