"""msoffcrypto-tool's encrypted workbooks, and its decryption of any encrypted workbook, in the corpus venv in isolated mode:

python -I encrypted.py encrypt <excel/basic.xlsx> <Files folder>
    writes encrypted/msoffcrypto.xlsx (password "secret") and encrypted/velvetsweatshop.xlsx (Excel's default password,
    "VelvetSweatshop"): OOXMLFile.encrypt over the plain package's bytes, agile AES-256 with SHA-512 and 100,000 spins.
python -I encrypted.py decrypt <file> <password> <plaintext out>
    decrypts an encrypted package, without verifying the password or the integrity (msoffcrypto-tool's verification fails
    on SHA-1, the default of POI and Excel 2010: it compares the whole decrypted hash, padded, with the 20-byte one), or an
    .xls (RC4, RC4 CryptoAPI or XOR, the password verified), writes the plaintext and prints one line: "ok", its length and
    SHA-256, and for an .xls the SHA-256 of its decrypted Workbook stream; or "failed" and the error, which the decrypted
    command records: msoffcrypto-tool decrypts neither AES-192 nor MD5, CFB or ciphers other than AES.
"""

import hashlib
import io
import os
import sys

import msoffcrypto
import olefile
from msoffcrypto.format.ooxml import OOXMLFile


def encrypt(plain, files):
	folder = os.path.join(files, "encrypted")
	os.makedirs(folder, exist_ok=True)
	for name, password in (("msoffcrypto.xlsx", "secret"), ("velvetsweatshop.xlsx", "VelvetSweatshop")):
		path = os.path.join(folder, name)
		with open(plain, "rb") as source, open(path, "wb") as target:
			OOXMLFile(source).encrypt(password, target)
		print("  " + path)


def decrypt(path, password, out):
	with open(path, "rb") as f:
		plaintext = io.BytesIO()
		try:
			office = msoffcrypto.OfficeFile(f)
			if office.format == "ooxml":
				office.load_key(password=password, verify_password=False)
			else:
				office.load_key(password=password)
			office.decrypt(plaintext)
		except Exception as e:
			print("failed %s: %s" % (type(e).__name__, " ".join(str(e).split())))
			return
	data = plaintext.getvalue()
	with open(out, "wb") as f:
		f.write(data)
	line = "ok %d %s" % (len(data), hashlib.sha256(data).hexdigest())
	if office.format != "ooxml":
		workbook = olefile.OleFileIO(io.BytesIO(data)).openstream("Workbook").read()
		line += " " + hashlib.sha256(workbook).hexdigest()
	print(line)


if sys.argv[1] == "encrypt":
	encrypt(sys.argv[2], sys.argv[3])
elif sys.argv[1] == "decrypt":
	decrypt(sys.argv[2], sys.argv[3], sys.argv[4])
else:
	raise SystemExit("unknown command " + sys.argv[1])
