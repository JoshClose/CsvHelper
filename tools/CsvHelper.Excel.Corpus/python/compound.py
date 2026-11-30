"""Lists the corpus's compound files with olefile, the structure oracle of Phase 10's compound-file reader, in the corpus
venv in isolated mode: python -I compound.py <Files folder> <compound.json> <file>...

Each file, relative to the Files folder, is opened with raise_defects=DEFECT_INCORRECT, so that a defect olefile counts
as incorrect, such as a stream shorter than its size, fails the run rather than reading short (olefile otherwise notes it
in parsing_issues and goes on). For each: its SHA-256, the header's major version and sector size, the root's class, and
every storage and stream, by path, in olefile's order, with each stream's size and SHA-256, and what olefile noted.
"""

import hashlib
import json
import os
import sys

import olefile


def listing(files, name):
	path = os.path.join(files, name)
	with open(path, "rb") as f:
		sha256 = hashlib.sha256(f.read()).hexdigest()
	ole = olefile.OleFileIO(path, raise_defects=olefile.DEFECT_INCORRECT)
	try:
		entries = []
		for parts in ole.listdir(streams=True, storages=True):
			entry = {"path": "/".join(parts)}
			if ole.get_type(parts) == olefile.STGTY_STREAM:
				data = ole.openstream(parts).read()
				if len(data) != ole.get_size(parts):
					raise SystemExit("%s: %s reads %d bytes of %d" % (name, entry["path"], len(data), ole.get_size(parts)))
				entry["type"] = "stream"
				entry["size"] = len(data)
				entry["sha256"] = hashlib.sha256(data).hexdigest()
			else:
				entry["type"] = "storage"
			entries.append(entry)
		return {
			"file": name,
			"sha256": sha256,
			"version": ole.dll_version,
			"sectorSize": ole.sector_size,
			"clsid": ole.root.clsid,
			"entries": entries,
			"issues": ["%s: %s" % (kind.__name__, message) for kind, message in ole.parsing_issues],
		}
	finally:
		ole.close()


files, target = sys.argv[1], sys.argv[2]
answers = {"olefile": olefile.__version__, "files": [listing(files, name) for name in sys.argv[3:]]}
with open(target, "w", encoding="utf-8", newline="\r\n") as f:
	f.write(json.dumps(answers, indent=2, ensure_ascii=False) + "\n")
print("  " + target)
