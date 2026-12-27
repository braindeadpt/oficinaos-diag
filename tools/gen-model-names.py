"""Gera src/OficinaDiag.Core/Data/android-models.tsv (código -> nome comercial).

Origem: github.com/androidtrackers/certified-android-devices (MIT), que espelha
a lista pública da Google de equipamentos certificados. O commit e o SHA-256
estão fixos: para atualizar, muda-se os dois e corre-se o script outra vez.

Uso: python tools/gen-model-names.py [by_model.json já descarregado]
"""
import hashlib
import json
import pathlib
import sys
import urllib.request

COMMIT = "592eb0a845c4e7988fd94f20a71edf4100223378"
SHA256 = "de6aa527f9ab64bad1446db93fd8dd25280a4ca9f58dc9f02b923638e844c383"
URL = f"https://raw.githubusercontent.com/androidtrackers/certified-android-devices/{COMMIT}/by_model.json"
LICENSE = """MIT License

Copyright (c) 2019 yshalsager

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE."""
OUT = pathlib.Path(__file__).parent.parent / "src/OficinaDiag.Core/Data/android-models.tsv"

if len(sys.argv) > 1:
    raw = pathlib.Path(sys.argv[1]).read_bytes()
else:
    with urllib.request.urlopen(URL, timeout=60) as response:
        raw = response.read()
if hashlib.sha256(raw).hexdigest() != SHA256:
    sys.exit("SHA-256 não confere: lista alterada ou download incompleto")

# A procura no Diag ignora maiúsculas, por isso os nomes juntam-se da mesma forma.
codes: dict[str, str] = {}
names: dict[str, dict[str, str]] = {}
named: dict[str, set[str]] = {}  # aparelhos com um nome diferente do código
unnamed: dict[str, set[str]] = {}  # aparelhos cujo nome é o próprio código
for model, entries in json.loads(raw).items():
    code = " ".join(model.split())
    # Com espaço já é um nome («Mi 9T»); a lista trocava-o pelo de outro mercado («Redmi K20»).
    if not code or " " in code:
        continue
    key = code.lower()
    codes.setdefault(key, code)
    for entry in entries:
        name = " ".join(entry["name"].split())
        if name and name.lower() != key:
            names.setdefault(key, {}).setdefault(name.lower(), name)
            named.setdefault(key, set()).add(entry["device"].lower())
        elif name:
            unnamed.setdefault(key, set()).add(entry["device"].lower())


def readable(name: str) -> bool:
    """Sem identificadores internos (A11_V_EEA) nem nomes em chinês ou japonês."""
    return "_" not in name and all(ord(c) < 0x2E80 for c in name)


# Código partilhado: fica o código à vista, nunca um palpite. Contam todos os nomes,
# mesmo os que não se mostram («V2312BA» é o Y78t e o Y100i长续航版), e também outro
# aparelho cujo nome é o próprio código. Só depois se vê se o nome serve à loja.
rows = sorted(
    (codes[k], name)
    for k, n in names.items()
    if len(n) == 1 and unnamed.get(k, set()) <= named[k] and readable(name := next(iter(n.values())))
)
OUT.write_text(
    "# Gerado por tools/gen-model-names.py; não editar à mão.\n"
    f"# Fonte: androidtrackers/certified-android-devices@{COMMIT}\n#\n"
    + "".join(f"# {line}".rstrip() + "\n" for line in LICENSE.splitlines())
    + "".join(f"{code}\t{name}\n" for code, name in rows),
    encoding="utf-8",
    newline="\n",
)
print(f"{len(rows)} modelos -> {OUT}")
