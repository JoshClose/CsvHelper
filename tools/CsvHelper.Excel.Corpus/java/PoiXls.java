import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.GeneralSecurityException;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Base64;
import java.util.HashMap;
import java.util.HexFormat;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

import org.apache.poi.hssf.record.DefaultRowHeightRecord;
import org.apache.poi.hssf.record.FilePassRecord;
import org.apache.poi.hssf.record.crypto.Biff8EncryptionKey;
import org.apache.poi.hssf.usermodel.HSSFFormulaEvaluator;
import org.apache.poi.hssf.usermodel.HSSFWorkbook;
import org.apache.poi.poifs.crypt.ChainingMode;
import org.apache.poi.poifs.crypt.CipherAlgorithm;
import org.apache.poi.poifs.crypt.Decryptor;
import org.apache.poi.poifs.crypt.EncryptionInfo;
import org.apache.poi.poifs.crypt.EncryptionMode;
import org.apache.poi.poifs.crypt.HashAlgorithm;
import org.apache.poi.poifs.filesystem.POIFSFileSystem;
import org.apache.poi.ss.SpreadsheetVersion;
import org.apache.poi.ss.formula.FormulaParseException;
import org.apache.poi.ss.usermodel.Cell;
import org.apache.poi.ss.usermodel.CellStyle;
import org.apache.poi.ss.usermodel.CellType;
import org.apache.poi.ss.usermodel.Font;
import org.apache.poi.ss.usermodel.FormulaError;
import org.apache.poi.ss.usermodel.RichTextString;
import org.apache.poi.ss.usermodel.Row;
import org.apache.poi.ss.usermodel.Sheet;
import org.apache.poi.ss.usermodel.SheetVisibility;
import org.apache.poi.ss.usermodel.Workbook;
import org.apache.poi.ss.util.CellRangeAddress;
import org.apache.poi.ss.util.CellReference;
import org.apache.poi.xssf.usermodel.XSSFWorkbook;

/**
 * Writes the corpus's other Apache POI files, the {@code .xls} ones from HSSF and the encrypted ones from POI's
 * encryptors, and decrypts an encrypted package for the corpus tool:
 * {@code java -cp <jars> PoiXls.java <command> <arguments>}. It reads the specs with {@link Corpus}'s JSON reader, which
 * the source launcher compiles from the same folder (Java 22 and later launch a program of several source files).
 *
 * <p>{@code write <basic.json> <typed.json> <messy.json> <Files folder>} writes, in this order:</p>
 * <ul>
 * <li>{@code poi/hssf.xls}, {@code poi/typed.xls} and {@code poi/messy.xls}: HSSF, a third {@code .xls} writer beside
 * Excel and LibreOffice, from the basic, typed and messy workbooks' specs. Each holds what HSSF can write, and what it
 * leaves out is printed: a chartsheet, a phonetic run, a cell past {@code .xls}'s grid, a spill's or a table's cell, a
 * table, a formula POI's parser refuses for {@code .xls}, and a structured reference. The formulas get their results
 * from POI's own evaluator; one it can't compute keeps no result. See {@link #writeMessy}.</li>
 * <li>{@code poi/tiny.xlsx}: the smallest workbook XSSF writes, one sheet with one cell, a package under 4,096
 * bytes.</li>
 * <li>{@code encrypted/poi-agile-*.xlsx} and {@code encrypted/poi-standard-*.xlsx}: POI encrypts the bytes of
 * {@code excel/basic.xlsx}, unchanged, with agile and standard encryption's ciphers and hashes (see
 * {@link #variants}), among them 3DES, RC2, CFB chaining and MD5, which the library doesn't support.</li>
 * <li>{@code encrypted/poi-tiny-agile.xlsx}: {@code poi/tiny.xlsx}'s bytes encrypted (agile, AES-256, SHA-512), an
 * {@code EncryptedPackage} stream small enough for the compound file's mini stream.</li>
 * <li>{@code encrypted/poi-cryptoapi.xls} and {@code encrypted/poi-rc4.xls}: HSSF reads {@code poi/hssf.xls} and
 * writes it again with a password, in RC4 CryptoAPI and in binary RC4.</li>
 * </ul>
 * <p>Every encrypted file's password is {@code secret}. HSSF writes Java's {@code user.name}, the user's name, into
 * each {@code .xls}'s {@code WriteAccess} record, so the tool's name goes there instead, as Corpus.java makes it the
 * XSSF files' creator. The {@code .xls} files hold only their {@code Workbook} stream: HSSF writes no property sets
 * for a workbook that has none.</p>
 *
 * <p>{@code decrypt <encrypted file> <Base64 password> <plaintext out>} decrypts an encrypted OOXML package with POI, the
 * oracle of its plaintext, and prints one line, which the corpus tool reads: {@code ok <length> <SHA-256>}, the
 * plaintext's length and its hash in lowercase hex, once the plaintext is written, or {@code refused <reason>} when the
 * password doesn't verify. The password comes as the Base64 of its UTF-8 bytes ({@code c2VjcmV0} for {@code secret}):
 * the Java launcher decodes Windows' command line in the ANSI code page, which mangles a character past it, and the
 * corpus has a password with U+1F600.</p>
 *
 * <p>Anything else that fails throws, and the program exits with a non-zero code.</p>
 */
public final class PoiXls
{
	/** The features of the basic workbook's cells that HSSF writes (as Corpus.java's for XSSF). */
	private static final Set<String> FEATURES = Set.of("control", "long", "rich", "formula", "date");

	/** The features of the typed workbook's cells that HSSF writes (as Corpus.java's for XSSF). */
	private static final Set<String> TYPED_FEATURES = Set.of("formatId", "error", "formula", "array", "name", "newer", "date");

	/** The password of every encrypted file. */
	private static final String PASSWORD = "secret";

	/** The name the files give as their writer: the core properties' creator, and the {@code .xls} files' user. */
	private static final String CREATOR = "CsvHelper.Excel.Corpus";

	/** Not created: the class only has its entry point. */
	private PoiXls()
	{
	}

	/**
	 * Runs a command: {@code write} or {@code decrypt}.
	 *
	 * @param args the command and its arguments
	 * @throws IOException when a file can't be read or written
	 * @throws GeneralSecurityException when encryption or decryption fails
	 * @throws IllegalArgumentException when the arguments are neither command's, or the password isn't Base64
	 */
	public static void main(String[] args) throws IOException, GeneralSecurityException
	{
		if (args.length == 5 && "write".equals(args[0]))
		{
			write(Path.of(args[1]), Path.of(args[2]), Path.of(args[3]), Path.of(args[4]));
		}
		else if (args.length == 4 && "decrypt".equals(args[0]))
		{
			decrypt(Path.of(args[1]), new String(Base64.getDecoder().decode(args[2]), StandardCharsets.UTF_8), Path.of(args[3]));
		}
		else
		{
			throw new IllegalArgumentException("Usage: PoiXls.java write <basic.json> <typed.json> <messy.json> <Files folder>, or PoiXls.java decrypt <encrypted file> <password, Base64 of its UTF-8> <plaintext out>.");
		}
	}

	/**
	 * Writes every file, each path printed once written.
	 *
	 * @param basicJson the basic workbook's spec
	 * @param typedJson the typed workbook's spec
	 * @param messyJson the messy workbook's spec
	 * @param files the corpus folder, which holds {@code excel/basic.xlsx}
	 * @throws IOException when a file can't be read or written
	 * @throws GeneralSecurityException when encryption fails
	 */
	private static void write(Path basicJson, Path typedJson, Path messyJson, Path files) throws IOException, GeneralSecurityException
	{
		var basic = Corpus.asList(new Corpus.Json(Files.readString(basicJson, StandardCharsets.UTF_8)).read());
		var typed = Corpus.asMap(new Corpus.Json(Files.readString(typedJson, StandardCharsets.UTF_8)).read());
		var messy = Corpus.asMap(new Corpus.Json(Files.readString(messyJson, StandardCharsets.UTF_8)).read());
		var poi = Files.createDirectories(files.resolve("poi"));
		var encrypted = Files.createDirectories(files.resolve("encrypted"));

		var hssf = poi.resolve("hssf.xls");
		try (var workbook = new HSSFWorkbook())
		{
			writeBasic(basic, workbook);
			evaluateAll(workbook);
			saveXls(workbook, hssf);
		}

		try (var workbook = new HSSFWorkbook())
		{
			writeTyped(typed, workbook);
			saveXls(workbook, poi.resolve("typed.xls"));
		}

		try (var workbook = new HSSFWorkbook())
		{
			writeMessy(messy, workbook);
			saveXls(workbook, poi.resolve("messy.xls"));
		}

		var tiny = poi.resolve("tiny.xlsx");
		try (var workbook = new XSSFWorkbook())
		{
			workbook.getProperties().getCoreProperties().setCreator(CREATOR);
			workbook.createSheet("Data").createRow(0).createCell(0).setCellValue("tiny");
			save(workbook, tiny);
		}

		var plain = Files.readAllBytes(files.resolve("excel").resolve("basic.xlsx"));
		for (var variant : variants().entrySet())
		{
			encrypt(plain, variant.getValue(), encrypted.resolve(variant.getKey()));
		}

		encrypt(Files.readAllBytes(tiny), new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes256, HashAlgorithm.sha512, 256, 16, ChainingMode.cbc), encrypted.resolve("poi-tiny-agile.xlsx"));

		encryptXls(hssf, EncryptionMode.cryptoAPI, encrypted.resolve("poi-cryptoapi.xls"));
		encryptXls(hssf, EncryptionMode.binaryRC4, encrypted.resolve("poi-rc4.xls"));
	}

	/**
	 * The encryptions of {@code excel/basic.xlsx}, by file name: agile with AES-128 and SHA-1 (SHA-1's padding), AES-192
	 * and SHA-256 (AES-192's key), and AES-256 and SHA-384; standard with POI's default, AES-128, and with AES-256; and
	 * agile with 3DES, RC2, CFB chaining and MD5, which the library doesn't support.
	 *
	 * @return each file's name and encryption, in order
	 */
	private static Map<String, EncryptionInfo> variants()
	{
		var variants = new LinkedHashMap<String, EncryptionInfo>();
		variants.put("poi-agile-aes128-sha1.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes128, HashAlgorithm.sha1, 128, 16, ChainingMode.cbc));
		variants.put("poi-agile-aes192-sha256.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes192, HashAlgorithm.sha256, 192, 16, ChainingMode.cbc));
		variants.put("poi-agile-aes256-sha384.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes256, HashAlgorithm.sha384, 256, 16, ChainingMode.cbc));
		variants.put("poi-standard-aes128.xlsx", new EncryptionInfo(EncryptionMode.standard));
		variants.put("poi-standard-aes256.xlsx", new EncryptionInfo(EncryptionMode.standard, CipherAlgorithm.aes256, HashAlgorithm.sha1, 256, 16, ChainingMode.ecb));
		variants.put("poi-agile-3des.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.des3, HashAlgorithm.sha1, 192, 8, ChainingMode.cbc));
		variants.put("poi-agile-rc2.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.rc2, HashAlgorithm.sha1, 128, 8, ChainingMode.cbc));
		variants.put("poi-agile-cfb.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes128, HashAlgorithm.sha1, 128, 16, ChainingMode.cfb));
		variants.put("poi-agile-md5.xlsx", new EncryptionInfo(EncryptionMode.agile, CipherAlgorithm.aes128, HashAlgorithm.md5, 128, 16, ChainingMode.cbc));

		return variants;
	}

	/**
	 * Encrypts a package's bytes, unchanged, into a compound file, and prints its path.
	 *
	 * @param plain the package's bytes
	 * @param info the encryption
	 * @param path the encrypted file
	 * @throws IOException when the file can't be written
	 * @throws GeneralSecurityException when encryption fails
	 */
	private static void encrypt(byte[] plain, EncryptionInfo info, Path path) throws IOException, GeneralSecurityException
	{
		try (var fs = new POIFSFileSystem())
		{
			var encryptor = info.getEncryptor();
			encryptor.confirmPassword(PASSWORD);
			try (OutputStream stream = encryptor.getDataStream(fs))
			{
				stream.write(plain);
			}

			try (var file = Files.newOutputStream(path))
			{
				fs.writeFilesystem(file);
			}
		}

		System.out.println("  " + path);
	}

	/**
	 * Writes an {@code .xls} again with HSSF, encrypted: HSSF writes an RC4 CryptoAPI {@code FilePass} when a password is
	 * set and the workbook has none, and keeps and uses another mode's, put in first after the {@code BOF}.
	 *
	 * @param plain the plain {@code .xls}
	 * @param mode {@link EncryptionMode#cryptoAPI} or {@link EncryptionMode#binaryRC4}
	 * @param path the encrypted file
	 * @throws IOException when a file can't be read or written
	 */
	private static void encryptXls(Path plain, EncryptionMode mode, Path path) throws IOException
	{
		try (var stream = Files.newInputStream(plain); var workbook = new HSSFWorkbook(stream))
		{
			if (mode != EncryptionMode.cryptoAPI)
			{
				workbook.getInternalWorkbook().getWorkbookRecordList().add(1, new FilePassRecord(mode));
			}

			Biff8EncryptionKey.setCurrentUserPassword(PASSWORD);
			saveXls(workbook, path);
		}
		finally
		{
			Biff8EncryptionKey.setCurrentUserPassword(null);
		}
	}

	/**
	 * Decrypts an encrypted OOXML package with POI, writes its plaintext and prints {@code ok}, its length and its
	 * SHA-256, or prints {@code refused} when the password doesn't verify.
	 *
	 * @param file the encrypted file
	 * @param password the password
	 * @param out the plaintext's file
	 * @throws IOException when a file can't be read or written, or the plaintext's length isn't the package's
	 * @throws GeneralSecurityException when decryption fails
	 */
	private static void decrypt(Path file, String password, Path out) throws IOException, GeneralSecurityException
	{
		try (var fs = new POIFSFileSystem(file.toFile(), true))
		{
			var decryptor = Decryptor.getInstance(new EncryptionInfo(fs));
			if (!decryptor.verifyPassword(password))
			{
				System.out.println("refused wrong password");

				return;
			}

			byte[] plain;
			try (InputStream stream = decryptor.getDataStream(fs))
			{
				plain = stream.readAllBytes();
			}

			if (plain.length != decryptor.getLength())
			{
				throw new IOException("The plaintext has " + plain.length + " bytes, but the package's size is " + decryptor.getLength() + ".");
			}

			Files.write(out, plain);
			System.out.println("ok " + plain.length + " " + sha256(plain));
		}
	}

	/**
	 * Writes the basic workbook's worksheets (Corpus.write's, for HSSF), and prints what HSSF leaves out: the
	 * chartsheet, and the cells of a feature it doesn't write.
	 *
	 * @param spec the basic workbook's sheets
	 * @param workbook the workbook to write
	 * @throws IllegalArgumentException when a cell's type is not one HSSF writes
	 */
	private static void writeBasic(List<Object> spec, HSSFWorkbook workbook)
	{
		var bold = workbook.createFont();
		bold.setBold(true);
		var styles = new HashMap<String, CellStyle>();
		for (var item : spec)
		{
			var sheetSpec = Corpus.asMap(item);
			if (!"worksheet".equals(sheetSpec.get("kind")))
			{
				System.out.println("  left out the " + sheetSpec.get("kind") + " " + sheetSpec.get("name"));

				continue;
			}

			var sheet = workbook.createSheet((String)sheetSpec.get("name"));
			var index = workbook.getSheetIndex(sheet);
			switch ((String)sheetSpec.get("state"))
			{
				case "hidden" -> workbook.setSheetVisibility(index, SheetVisibility.HIDDEN);
				case "veryHidden" -> workbook.setSheetVisibility(index, SheetVisibility.VERY_HIDDEN);
				default ->
				{
				}
			}

			for (var rowItem : Corpus.asList(sheetSpec.get("rows")))
			{
				var rowSpec = Corpus.asMap(rowItem);
				var rowNumber = ((Double)rowSpec.get("row")).intValue();
				var row = sheet.createRow(rowNumber - 1);
				for (var cellItem : Corpus.asList(rowSpec.get("cells")))
				{
					var cellSpec = Corpus.asMap(cellItem);
					var feature = (String)cellSpec.get("feature");
					if (feature == null || FEATURES.contains(feature))
					{
						writeBasicCell(workbook, row, cellSpec, bold, styles);
					}
					else
					{
						System.out.println("  left out " + sheet.getSheetName() + "!" + cellSpec.get("column") + rowNumber + " (" + feature + ")");
					}
				}
			}
		}
	}

	/**
	 * Writes a cell of the basic workbook.
	 *
	 * @param workbook the workbook
	 * @param row the cell's row
	 * @param spec the cell's spec
	 * @param bold the bold font, for rich text
	 * @param styles the date styles made so far, by format code
	 * @throws IllegalArgumentException when the cell's type is not one HSSF writes
	 */
	private static void writeBasicCell(Workbook workbook, Row row, Map<String, Object> spec, Font bold, Map<String, CellStyle> styles)
	{
		var cell = row.createCell(CellReference.convertColStringToIndex((String)spec.get("column")));
		switch ((String)spec.get("type"))
		{
			case "Text" -> cell.setCellValue((String)spec.get("text"));
			case "Number" -> cell.setCellValue((Double)spec.get("number"));
			case "Bool" -> cell.setCellValue((Boolean)spec.get("bool"));
			case "Formula" -> cell.setCellFormula((String)spec.get("formula"));
			case "Date" -> writeDate(workbook, cell, spec, styles, null);
			case "Rich" -> cell.setCellValue(richText(workbook, Corpus.asList(spec.get("runs")), bold));
			default -> throw new IllegalArgumentException("The cell type " + spec.get("type") + " is not one POI writes.");
		}
	}

	/**
	 * Writes the typed workbook's names and sheets (Corpus.writeTyped's, for HSSF), then evaluates each formula on its
	 * own. It prints what it leaves out: a cell past {@code .xls}'s grid, a cell of a feature HSSF doesn't write, and a
	 * formula POI's parser refuses for {@code .xls}.
	 *
	 * @param typed the typed workbook's spec: its sheets and names
	 * @param workbook the workbook to write
	 * @throws IllegalArgumentException when a cell's type is not one HSSF writes
	 */
	private static void writeTyped(Map<String, Object> typed, HSSFWorkbook workbook)
	{
		for (var entry : Corpus.asMap(typed.get("names")).entrySet())
		{
			var name = workbook.createName();
			name.setNameName(entry.getKey());
			name.setRefersToFormula((String)entry.getValue());
		}

		// Every sheet first, so that a formula can refer to one after its own.
		for (var item : Corpus.asList(typed.get("sheets")))
		{
			workbook.createSheet((String)Corpus.asMap(item).get("name"));
		}

		var styles = new HashMap<String, CellStyle>();
		var formulas = new ArrayList<Cell>();
		for (var item : Corpus.asList(typed.get("sheets")))
		{
			var sheetSpec = Corpus.asMap(item);
			var sheet = workbook.getSheet((String)sheetSpec.get("name"));
			for (var rowItem : Corpus.asList(sheetSpec.get("rows")))
			{
				var rowSpec = Corpus.asMap(rowItem);
				var index = ((Double)rowSpec.get("row")).intValue() - 1;
				for (var cellItem : Corpus.asList(rowSpec.get("cells")))
				{
					var cellSpec = Corpus.asMap(cellItem);
					var feature = (String)cellSpec.get("feature");
					var column = CellReference.convertColStringToIndex((String)cellSpec.get("column"));
					var where = sheet.getSheetName() + "!" + cellSpec.get("column") + (index + 1);
					if (index > SpreadsheetVersion.EXCEL97.getLastRowIndex() || column > SpreadsheetVersion.EXCEL97.getLastColumnIndex())
					{
						System.out.println("  left out " + where + ": past .xls's grid");

						continue;
					}

					if (feature != null && !TYPED_FEATURES.contains(feature))
					{
						System.out.println("  left out " + where + " (" + feature + ")");

						continue;
					}

					// A row an array formula made already holds its cells, which createRow would replace.
					var row = sheet.getRow(index) != null ? sheet.getRow(index) : sheet.createRow(index);
					writeTypedCell(workbook, sheet, row, column, cellSpec, styles, formulas, where);
				}
			}
		}

		var evaluator = new HSSFFormulaEvaluator(workbook);
		for (var cell : formulas)
		{
			try
			{
				evaluator.evaluateFormulaCell(cell);
			}
			catch (RuntimeException e)
			{
				System.out.println("  no result for " + cell.getSheet().getSheetName() + "!" + cell.getAddress() + ": " + e.getMessage());
			}
		}
	}

	/**
	 * Writes a cell of the typed workbook: a value, an error constant, a number with its format, or a formula, which is
	 * left out when POI's parser refuses it for {@code .xls}.
	 *
	 * @param workbook the workbook
	 * @param sheet the cell's sheet
	 * @param row the cell's row
	 * @param column the cell's column index
	 * @param spec the cell's spec
	 * @param styles the styles made so far, by format id or code
	 * @param formulas the formula cells written so far, to evaluate
	 * @param where the cell's sheet and reference, for the message
	 * @throws IllegalArgumentException when the cell's type is not one HSSF writes
	 */
	private static void writeTypedCell(Workbook workbook, Sheet sheet, Row row, int column, Map<String, Object> spec, Map<String, CellStyle> styles, List<Cell> formulas, String where)
	{
		var cell = row.createCell(column);
		switch ((String)spec.get("type"))
		{
			case "Text" -> cell.setCellValue((String)spec.get("text"));
			case "Number" -> cell.setCellValue((Double)spec.get("number"));
			case "Bool" -> cell.setCellValue((Boolean)spec.get("bool"));
			case "Error" -> cell.setCellErrorValue(FormulaError.forString((String)spec.get("text")).getCode());
			case "Date" -> writeDate(workbook, cell, spec, styles, (Double)spec.get("formatId"));
			case "Formula" ->
			{
				var formula = (String)spec.get("formula");
				try
				{
					var array = (String)spec.get("array");
					if (array != null)
					{
						sheet.setArrayFormula(formula, CellRangeAddress.valueOf(array));
					}
					else
					{
						cell.setCellFormula(formula);
					}

					formulas.add(cell);
				}
				catch (FormulaParseException | IllegalArgumentException | IllegalStateException e)
				{
					row.removeCell(cell);
					System.out.println("  left out " + where + ", which POI can't parse for .xls: " + formula + " (" + e.getMessage() + ")");
				}
			}
			default -> throw new IllegalArgumentException("The cell type " + spec.get("type") + " is not one POI writes.");
		}
	}

	/**
	 * Writes a date, or a number, in its format: a built-in format id or a format code.
	 *
	 * @param workbook the workbook
	 * @param cell the cell
	 * @param spec the cell's spec
	 * @param styles the styles made so far, by format id or code
	 * @param id the built-in format id, or null for the spec's format code
	 */
	private static void writeDate(Workbook workbook, Cell cell, Map<String, Object> spec, Map<String, CellStyle> styles, Double id)
	{
		var key = id != null ? "id " + id.intValue() : (String)spec.get("format");
		var style = styles.computeIfAbsent(key, k ->
		{
			var created = workbook.createCellStyle();
			created.setDataFormat(id != null ? (short)id.intValue() : workbook.getCreationHelper().createDataFormat().getFormat((String)spec.get("format")));

			return created;
		});
		cell.setCellStyle(style);
		var date = (String)spec.get("date");
		if (date != null)
		{
			cell.setCellValue(LocalDateTime.parse(date));
		}
		else
		{
			cell.setCellValue((Double)spec.get("number"));
		}
	}

	/**
	 * Writes the messy workbook's worksheets and names (Corpus.writeMessy's, for HSSF): merged ranges, hidden rows and
	 * columns, a collapsed group, the filter's range with the rows it hides, the rows hidden from a row on (through
	 * {@code DefaultRowHeight}'s {@code fDyZero}) and the columns from a column to the grid's last, the print area and
	 * titles, and the other names, the hidden one hidden through its {@code NAME} record. It prints what it leaves out:
	 * the chartsheet and the tables, which HSSF doesn't write, and a formula or name POI can't write for {@code .xls},
	 * such as a structured reference. Every formula is evaluated, after the last sheet.
	 *
	 * @param messy the messy workbook's spec: its sheets and names
	 * @param workbook the workbook to write
	 * @throws IllegalArgumentException when a cell's type is not one of the messy workbook's
	 */
	private static void writeMessy(Map<String, Object> messy, HSSFWorkbook workbook)
	{
		var worksheets = new ArrayList<Map<String, Object>>();
		for (var item : Corpus.asList(messy.get("sheets")))
		{
			var sheetSpec = Corpus.asMap(item);
			if ("worksheet".equals(sheetSpec.get("kind")))
			{
				worksheets.add(sheetSpec);
				workbook.createSheet((String)sheetSpec.get("name"));
			}
			else
			{
				System.out.println("  left out the " + sheetSpec.get("kind") + " " + sheetSpec.get("name"));
			}
		}

		var formulas = new ArrayList<Map.Entry<Cell, String>>();
		for (var sheetSpec : worksheets)
		{
			var sheet = workbook.getSheet((String)sheetSpec.get("name"));
			for (var rowItem : Corpus.asList(sheetSpec.get("rows")))
			{
				var rowSpec = Corpus.asMap(rowItem);
				var row = sheet.createRow(((Double)rowSpec.get("row")).intValue() - 1);
				for (var cellItem : Corpus.asList(rowSpec.get("cells")))
				{
					var cellSpec = Corpus.asMap(cellItem);
					var cell = row.createCell(CellReference.convertColStringToIndex((String)cellSpec.get("column")));
					switch ((String)cellSpec.get("type"))
					{
						case "Text" -> cell.setCellValue((String)cellSpec.get("text"));
						case "Number" -> cell.setCellValue((Double)cellSpec.get("number"));
						case "Formula" -> formulas.add(Map.entry(cell, (String)cellSpec.get("formula")));
						default -> throw new IllegalArgumentException("The cell type " + cellSpec.get("type") + " is not one of the messy workbook's.");
					}
				}
			}

			for (var merge : Corpus.listOf(sheetSpec.get("merges")))
			{
				sheet.addMergedRegion(CellRangeAddress.valueOf((String)merge));
			}

			for (var tableItem : Corpus.listOf(sheetSpec.get("tables")))
			{
				System.out.println("  left out the table " + Corpus.asMap(tableItem).get("name") + ": HSSF writes no tables");
			}

			for (var column : Corpus.listOf(sheetSpec.get("hiddenColumns")))
			{
				sheet.setColumnHidden(CellReference.convertColStringToIndex((String)column), true);
			}

			for (var row : Corpus.listOf(sheetSpec.get("hiddenRows")))
			{
				sheet.getRow(((Double)row).intValue() - 1).setZeroHeight(true);
			}

			for (var groupItem : Corpus.listOf(sheetSpec.get("groups")))
			{
				var group = Corpus.asMap(groupItem);
				var first = ((Double)group.get("first")).intValue() - 1;
				sheet.groupRow(first, ((Double)group.get("last")).intValue() - 1);
				sheet.setRowGroupCollapsed(first, true);
			}

			if (sheetSpec.get("filter") != null)
			{
				var filter = Corpus.asMap(sheetSpec.get("filter"));
				sheet.setAutoFilter(CellRangeAddress.valueOf((String)filter.get("range")));
				for (var row : Corpus.asList(filter.get("hiddenRows")))
				{
					sheet.getRow(((Double)row).intValue() - 1).setZeroHeight(true);
				}
			}

			if (sheetSpec.get("hideRowsFrom") != null)
			{
				var record = (DefaultRowHeightRecord)sheet.getSheet().findFirstRecordBySid(DefaultRowHeightRecord.sid);
				record.setOptionFlags((short)(record.getOptionFlags() | 0x0002));
			}

			if (sheetSpec.get("hideColumnsFrom") != null)
			{
				for (var c = CellReference.convertColStringToIndex((String)sheetSpec.get("hideColumnsFrom")); c <= SpreadsheetVersion.EXCEL97.getLastColumnIndex(); c++)
				{
					sheet.setColumnHidden(c, true);
				}
			}
		}

		for (var formula : formulas)
		{
			try
			{
				formula.getKey().setCellFormula(formula.getValue());
			}
			catch (RuntimeException e)
			{
				var cell = formula.getKey();
				cell.getRow().removeCell(cell);
				System.out.println("  left out " + cell.getSheet().getSheetName() + "!" + cell.getAddress() + ", which POI can't parse for .xls: " + formula.getValue());
			}
		}

		evaluateAll(workbook);
		for (var nameItem : Corpus.asList(messy.get("names")))
		{
			writeName(workbook, Corpus.asMap(nameItem));
		}
	}

	/**
	 * Writes a defined name of the messy workbook: the print area and titles through POI's own calls, a structured
	 * reference not at all, and any other as a name, hidden through its {@code NAME} record when the spec's is, which is
	 * left out when POI can't write it for {@code .xls}.
	 *
	 * @param workbook the workbook
	 * @param spec the name's spec
	 */
	private static void writeName(HSSFWorkbook workbook, Map<String, Object> spec)
	{
		var nameName = (String)spec.get("name");
		var refersTo = (String)spec.get("refersTo");
		var sheetName = (String)spec.get("sheet");
		if ("Print_Area".equals(nameName))
		{
			workbook.setPrintArea(workbook.getSheetIndex(sheetName), refersTo.substring(refersTo.indexOf('!') + 1));

			return;
		}

		if ("Print_Titles".equals(nameName))
		{
			workbook.getSheet(sheetName).setRepeatingRows(CellRangeAddress.valueOf(refersTo.substring(refersTo.indexOf('!') + 1)));

			return;
		}

		// A structured reference fails in setRefersToFormula, and removeName then removes another name (POI's names list
		// and its NAME records are out of step once setAutoFilter has added _FilterDatabase), so it is never created.
		if (refersTo.contains("["))
		{
			System.out.println("  left out the name " + nameName + ", a structured reference, which .xls can't hold: " + refersTo);

			return;
		}

		var name = workbook.createName();
		try
		{
			name.setNameName(nameName);
			if (sheetName != null)
			{
				name.setSheetIndex(workbook.getSheetIndex(sheetName));
			}

			name.setRefersToFormula(refersTo);
			if (Boolean.TRUE.equals(spec.get("hidden")))
			{
				var internal = workbook.getInternalWorkbook();
				for (var i = 0; i < internal.getNumNames(); i++)
				{
					if (internal.getNameRecord(i).getNameText().equals(nameName))
					{
						internal.getNameRecord(i).setHidden(true);
					}
				}
			}
		}
		catch (RuntimeException e)
		{
			workbook.removeName(name);
			System.out.println("  left out the name " + nameName + ", which POI can't write for .xls: " + refersTo + " (" + e.getMessage() + ")");
		}
	}

	/**
	 * Evaluates every formula of a workbook, each on its own, and prints those POI can't evaluate, which keep no result.
	 *
	 * @param workbook the workbook
	 */
	private static void evaluateAll(HSSFWorkbook workbook)
	{
		var evaluator = new HSSFFormulaEvaluator(workbook);
		for (var sheet : workbook)
		{
			for (var row : sheet)
			{
				for (var cell : row)
				{
					if (cell.getCellType() == CellType.FORMULA)
					{
						try
						{
							evaluator.evaluateFormulaCell(cell);
						}
						catch (RuntimeException e)
						{
							System.out.println("  no result for " + sheet.getSheetName() + "!" + cell.getAddress() + ": " + e.getMessage());
						}
					}
				}
			}
		}
	}

	/**
	 * Makes a rich text from its runs, the bold ones in the bold font.
	 *
	 * @param workbook the workbook
	 * @param runs the runs' specs
	 * @param bold the bold font
	 * @return the rich text
	 */
	private static RichTextString richText(Workbook workbook, List<Object> runs, Font bold)
	{
		var text = new StringBuilder();
		for (var run : runs)
		{
			text.append((String)Corpus.asMap(run).get("text"));
		}

		var rich = workbook.getCreationHelper().createRichTextString(text.toString());
		var start = 0;
		for (var run : runs)
		{
			var runSpec = Corpus.asMap(run);
			var end = start + ((String)runSpec.get("text")).length();
			if (Boolean.TRUE.equals(runSpec.get("bold")))
			{
				rich.applyFont(start, end, bold);
			}

			start = end;
		}

		return rich;
	}

	/**
	 * Saves an {@code .xls} and prints its path, its {@code WriteAccess} record naming the tool instead of the user HSSF
	 * puts there.
	 *
	 * @param workbook the workbook
	 * @param path the file
	 * @throws IOException when the file can't be written
	 */
	private static void saveXls(HSSFWorkbook workbook, Path path) throws IOException
	{
		workbook.getInternalWorkbook().getWriteAccess().setUsername(CREATOR);
		save(workbook, path);
	}

	/**
	 * Saves a workbook and prints its path.
	 *
	 * @param workbook the workbook
	 * @param path the file
	 * @throws IOException when the file can't be written
	 */
	private static void save(Workbook workbook, Path path) throws IOException
	{
		try (var stream = Files.newOutputStream(path))
		{
			workbook.write(stream);
		}

		System.out.println("  " + path);
	}

	/**
	 * The SHA-256 of bytes, in lowercase hex.
	 *
	 * @param bytes the bytes
	 * @return the hash
	 * @throws NoSuchAlgorithmException when the JDK has no SHA-256
	 */
	private static String sha256(byte[] bytes) throws NoSuchAlgorithmException
	{
		return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(bytes));
	}
}
