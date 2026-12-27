"""Gera src/OficinaDiag.Core/Data/spyware-android.tsv (pacote -> família e tipo).

Origem: github.com/AssoEchap/stalkerware-indicators (CC-BY 4.0). O commit e os
SHA-256 estão fixos: para atualizar, mudam-se os três e corre-se outra vez.

Uso: python tools/gen-spyware-list.py [pasta com ioc.yaml e watchware.yaml]
"""
import hashlib
import pathlib
import re
import sys
import urllib.request

COMMIT = "426156175adc84af7fbdd41486c046f9ecb40436"
SOURCES = {
    "ioc.yaml": "e4b16e6044c73ca144385a5fb00f26c755dac7408d07cf9fa3a2d971b652133d",
    "watchware.yaml": "e1e54f8bcd762aa6309b297153b7aa6e55267fc6bac7f77a9347467b30967708",
}
URL = f"https://raw.githubusercontent.com/AssoEchap/stalkerware-indicators/{COMMIT}/"
OUT = pathlib.Path(__file__).parent.parent / "src/OficinaDiag.Core/Data/spyware-android.tsv"

# Na origem estão em ioc.yaml, mas vendem-se às claras como antirroubo, localização,
# controlo parental ou assistência: pergunta-se à pessoa, não se acusa.
CONTROL_FAMILIES = {
    "AndroidLost", "AntiFurtoDroid", "Cerberus", "FindMyKids", "SMSForward",
    "Traccar", "TrackView", "WheresMyDroid", "WiseMo", "bark",
}
# A exceção à exceção: a versão feita para não se ver.
HIDDEN_VARIANTS = {"org.traccar.client.hidden"}


def load(name: str) -> str:
    if len(sys.argv) > 1:
        raw = (pathlib.Path(sys.argv[1]) / name).read_bytes()
    else:
        with urllib.request.urlopen(URL + name, timeout=60) as response:
            raw = response.read()
    if hashlib.sha256(raw).hexdigest() != SOURCES[name]:
        sys.exit(f"SHA-256 não confere: {name}")
    return raw.decode("utf-8")


def packages(text: str):
    """Só o que interessa deste YAML: «- name:» e a lista «packages:» de cada entrada."""
    family = section = None
    for line in text.splitlines():
        if line.startswith("- name:"):
            family, section = line[7:].strip(), None
        elif match := re.match(r"  (\w+):", line):
            section = match[1]
        elif section == "packages" and (match := re.match(r"  +- (\S+)$", line)):
            yield match[1], family


found: dict[str, tuple[set[str], str]] = {}
for package, family in packages(load("ioc.yaml")):
    control = family in CONTROL_FAMILIES and package not in HIDDEN_VARIANTS
    families, kind = found.get(package, (set(), "control"))
    found[package] = (families | {family}, "control" if control and kind == "control" else "spyware")
for package, family in packages(load("watchware.yaml")):
    families, _ = found.get(package, (set(), "control"))
    found[package] = (families | {family}, "control")

OUT.write_text(
    "# Gerado por tools/gen-spyware-list.py; não editar à mão.\n"
    f"# Fonte: AssoEchap/stalkerware-indicators@{COMMIT}\n"
    "# Licença: CC BY 4.0, https://creativecommons.org/licenses/by/4.0/\n"
    "# Alterações: só os nomes de pacote e as famílias; apps vendidas às claras passam a «control».\n"
    + "".join(f"{p}\t{kind}\t{' / '.join(sorted(f))}\n" for p, (f, kind) in sorted(found.items())),
    encoding="utf-8",
    newline="\n",
)
kinds = [kind for _, kind in found.values()]
print(f"{kinds.count('spyware')} spyware, {kinds.count('control')} control -> {OUT}")
