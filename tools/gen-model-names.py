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
named: dict[str, set[str]] = {}  # aparelhos com nome comercial útil
unnamed: dict[str, set[str]] = {}  # aparelhos cujo nome é o código ou um id interno
for model, entries in json.loads(raw).items():
    code = " ".join(model.split())
    # Com espaço já é um nome («Mi 9T»); a lista trocava-o pelo de outro mercado («Redmi K20»).
    if not code or " " in code:
        continue
    key = code.lower()
    codes.setdefault(key, code)
    for entry in entries:
        name = " ".join(entry["name"].split())
        # Nome igual ao código ou identificador interno (A11_V_EEA) não ajuda a loja.
        readable = "_" not in name and all(ord(c) < 0x2E80 for c in name)  # sem ids internos nem CJK
        if name and name.lower() != key and readable:
            names.setdefault(key, {}).setdefault(name.lower(), name)
            named.setdefault(key, set()).add(entry["device"].lower())
        elif name:
            unnamed.setdefault(key, set()).add(entry["device"].lower())

# Código partilhado: fica o código à vista, nunca um palpite. Conta também outro
# aparelho cujo nome é o próprio código («moto g(7)» não é o «moto g(8) plus»).
rows = sorted(
    (codes[k], next(iter(n.values())))
    for k, n in names.items()
    if len(n) == 1 and unnamed.get(k, set()) <= named[k]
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
