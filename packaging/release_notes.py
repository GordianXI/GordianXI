#!/usr/bin/env python3
"""Release notes for package-release.yml (#1404). Reads and writes files only; the workflow talks to GitHub.

  release_notes.py trial --template .github/release-drafter.yml --tag TAG --about TEXT --out FILE
      The notes a release would have, from Release Drafter's own template, under a note that this is a trial.

  release_notes.py checksums --notes FILE --checksums FILE --repo OWNER/NAME --commit SHA --out FILE
      Puts the collapsed "Verify your download" section at the end of the notes. A section from an earlier run is replaced;
      the rest of the notes stays as it is. The checksums file is in sha256sum's format.
"""
import argparse
import re
import sys

START = "<!-- verify-download: written by package-release.yml"
END = "<!-- /verify-download -->"


def read(path):
    with open(path, encoding="utf-8-sig", newline="") as f:
        return f.read()


def write(path, text):
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write(text)


def template_text(config):
    """The `template: |` block of release-drafter.yml. The runner's Python has no YAML parser we can rely on."""
    block = re.search(r"^template: \|\n((?:  .*\n|\n)+)", config.replace("\r\n", "\n"), re.MULTILINE)
    if not block:
        sys.exit("No 'template: |' block in the Release Drafter configuration.")
    return re.sub(r"^  ", "", block.group(1), flags=re.MULTILINE)


def trial(args):
    notes = template_text(read(args.template))
    notes = notes.replace("v$RESOLVED_VERSION", args.tag).replace("$CHANGES", "- A release lists its merged pull requests here.")
    left = re.findall(r"\$[A-Z_]+", notes)
    if left:
        sys.exit(f"The template uses variables a trial cannot fill: {left}")
    write(args.out, f"> [!WARNING]\n> {args.about}\n\n{notes.strip()}\n")


def checksums(args):
    sums = []
    for line in read(args.checksums).splitlines():
        match = re.fullmatch(r"([0-9a-f]{64}) [ *](\S+)", line)
        if not match:
            sys.exit(f"Not a checksum line: {line!r}")
        sums.append(f"{match[1]}  {match[2]}")
    if not sums:
        sys.exit("No checksums.")

    notes = read(args.notes)
    notes = re.sub(re.escape(START) + r".*?" + re.escape(END), "", notes, flags=re.DOTALL).rstrip()
    if START in notes or END in notes:
        sys.exit("The notes hold half of a 'Verify your download' section: remove it by hand.")

    example = sums[0].split()[1]
    section = f"""{START} from {args.commit}; a new run replaces it -->
<details>
<summary><b>Verify your download</b></summary>

SHA-256:
```
{chr(10).join(sums)}
```
To see a file's own: `Get-FileHash <file>` on Windows, `sha256sum <file>` on Linux, `shasum -a 256 <file>` on a Mac.

Each file also has signed proof that this repository's release workflow built it, and a signed list of every package inside (a CycloneDX SBOM). Check them with the [GitHub CLI](https://cli.github.com/):
```
gh attestation verify {example} -R {args.repo}
gh attestation verify {example} -R {args.repo} --predicate-type https://cyclonedx.org/bom --format json
```
The second command prints the SBOM too. These are not code signatures, so Windows and macOS still warn at the first start.

</details>
{END}
"""
    write(args.out, (notes + "\n\n" if notes else "") + section)


def main():
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(required=True)
    command = commands.add_parser("trial")
    for name in ("template", "tag", "about", "out"):
        command.add_argument(f"--{name}", required=True)
    command.set_defaults(run=trial)
    command = commands.add_parser("checksums")
    for name in ("notes", "checksums", "repo", "commit", "out"):
        command.add_argument(f"--{name}", required=True)
    command.set_defaults(run=checksums)
    args = parser.parse_args()
    args.run(args)


if __name__ == "__main__":
    main()
