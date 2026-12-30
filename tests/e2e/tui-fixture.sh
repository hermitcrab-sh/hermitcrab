#!/usr/bin/env bash
# Create a disposable profile preview. Pass its printed HOME and --source "$HOME/.local/share/chezmoi".
set -euo pipefail

root="$(mktemp -d)"
home="$(cd "$root" && pwd -P)/home"
src="$home/.local/share/chezmoi"
mkdir -p "$src/dot_config/ghostty"

printf 'eval "$(starship init zsh)"\nalias ll="eza -la --git"\nalias hc="hermitcrab"\nexport EDITOR=nvim\n' > "$src/dot_zshrc"
printf '[user]\n  name = Fixture\n' > "$src/dot_gitconfig"
printf 'font-family = JetBrains Mono\ntheme = nocturne\n' > "$src/dot_config/ghostty/config"
cat > "$src/hermitcrab.yaml" <<'YAML'
groups:
  base:
    cli: [git, jq]
    dotfiles: [.zshrc, .gitconfig, .config/ghostty/config]
    manual: {1password-signin: Sign in to 1Password}
    wishes: {screenshots-folder: Choose a screenshots folder}
  dev:
    toolchains:
      node: {via: fnm, versions: ["22", "24"], default: "24"}
profiles:
  personal: {includes: [base, dev]}
  office: {includes: [base]}
YAML

cp "$src/dot_gitconfig" "$home/.gitconfig"
printf 'export EDITOR=nano\n' > "$home/.zshrc"
echo "$home"
