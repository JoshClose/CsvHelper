"""Writes LibreOffice's encrypted workbooks, run by LibreOffice's own Python in isolated mode:
"C:\\Program Files\\LibreOffice\\program\\python.exe" -I libreoffice.py <soffice.exe> <Files folder> <profile folder>.

Starts a headless soffice in the throwaway profile, connects to it through UNO, and stores excel/basic.xlsx as
encrypted/libreoffice.xlsx ("Calc MS Excel 2007 XML": standard encryption) and encrypted/libreoffice-chart.xls ("MS Excel
97": binary RC4, with the chart Excel refuses), and excel/typed.xlsx as encrypted/libreoffice.xls, each with the password
"secret" in storeToURL's descriptor, which --convert-to has no way to give. The uno module is beside the interpreter, in
LibreOffice's program folder, which isolated mode leaves off sys.path, so the script puts it there.
"""

import os
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(sys.executable))

import uno
from com.sun.star.beans import PropertyValue

PASSWORD = "secret"


def url(path):
	return uno.systemPathToFileUrl(os.path.abspath(path))


def properties(**values):
	result = []
	for name, value in values.items():
		p = PropertyValue()
		p.Name = name
		p.Value = value
		result.append(p)
	return tuple(result)


def connect(soffice, profile):
	pipe = "csvhelper_excel_corpus_%d" % os.getpid()
	process = subprocess.Popen([soffice, "--headless", "--invisible", "--nologo", "--norestore", "--nodefault",
		"-env:UserInstallation=" + url(profile), "--accept=pipe,name=%s;urp;StarOffice.ComponentContext" % pipe])
	local = uno.getComponentContext()
	resolver = local.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", local)
	for _ in range(240):
		try:
			context = resolver.resolve("uno:pipe,name=%s;urp;StarOffice.ComponentContext" % pipe)
			return process, context.ServiceManager.createInstanceWithContext("com.sun.star.frame.Desktop", context)
		except Exception:
			if process.poll() is not None:
				raise SystemExit("soffice exited with %d before answering" % process.returncode)
			time.sleep(0.5)
	process.kill()
	raise SystemExit("soffice didn't answer in two minutes")


def store(desktop, source, targets):
	document = desktop.loadComponentFromURL(url(source), "_blank", 0, properties(Hidden=True, ReadOnly=True))
	if document is None:
		raise SystemExit("LibreOffice didn't load " + source)
	try:
		for target, filter_name in targets:
			document.storeToURL(url(target), properties(FilterName=filter_name, Overwrite=True, Password=PASSWORD))
			print("  " + target)
	finally:
		document.close(True)


soffice, files, profile = sys.argv[1], os.path.abspath(sys.argv[2]), os.path.abspath(sys.argv[3])
encrypted = os.path.join(files, "encrypted")
os.makedirs(encrypted, exist_ok=True)
process, desktop = connect(soffice, profile)
try:
	store(desktop, os.path.join(files, "excel", "basic.xlsx"), [
		(os.path.join(encrypted, "libreoffice.xlsx"), "Calc MS Excel 2007 XML"),
		(os.path.join(encrypted, "libreoffice-chart.xls"), "MS Excel 97")])
	store(desktop, os.path.join(files, "excel", "typed.xlsx"), [(os.path.join(encrypted, "libreoffice.xls"), "MS Excel 97")])
finally:
	try:
		desktop.terminate()
	except Exception:
		pass
	try:
		process.wait(timeout=60)
	except subprocess.TimeoutExpired:
		process.kill()
		process.wait()
