"""Keep Revit TXT rows authoritative and use DeffrelDB only for coordination."""

import codecs
from copy import copy
import hashlib
import os
import re
import sys
import uuid
from contextlib import contextmanager


def source_id(path):
    return hashlib.sha256(
        os.path.normcase(os.path.abspath(path)).encode("utf-8")
    ).hexdigest()


def sidecar_path(path, folder=None):
    if not folder:
        folder = os.path.join(
            os.environ["LOCALAPPDATA"], "pyRevit", "Keynotes", source_id(path)
        )
    return os.path.join(
        folder, os.path.splitext(os.path.basename(path))[0] + ".pyrevit"
    )


def _read(path):
    with open(path, "rb") as stream:
        return stream.read()


_FORMAT_ERROR = (
    "Unrecognized keynote database or encoding. Check the file before editing."
)
_METADATA = re.compile(
    r"(?:^|[\r\n])[ \t]*#[ \t]*(?:[-=]+[ \t]*)?@(?:datastore|table)\("
)


def _decode(data):
    try:
        return _decode_bytes(data)
    except UnicodeDecodeError:
        raise ValueError(_FORMAT_ERROR)


def _decode_bytes(data):
    for bom, encoding in (
        (codecs.BOM_UTF16_LE, "utf-16-le"),
        (codecs.BOM_UTF16_BE, "utf-16-be"),
        (codecs.BOM_UTF8, "utf-8"),
    ):
        if data.startswith(bom):
            return bom, encoding, data[len(bom) :].decode(encoding)
    if not data:
        return codecs.BOM_UTF16_LE, "utf-16-le", ""
    try:
        return b"", "utf-8", data.decode("utf-8")
    except UnicodeDecodeError:
        if re.search(b"[\x81\x8d\x8f\x90\x9d]", data):
            raise ValueError(_FORMAT_ERROR)
        return b"", "cp1252", data.decode("cp1252")


def embedded(path):
    text = _decode(_read(path))[2]
    if text.startswith("# @datastore("):
        return True
    _validate_plain(text)
    return False


def _validate_plain(text):
    if "\x00" in text or _METADATA.search(text):
        raise ValueError(_FORMAT_ERROR)


@contextmanager
def _guard(path):
    if sys.platform == "cli" or (os.name == "nt" and "clr" in sys.modules):
        from System.IO import FileAccess, FileMode, FileOptions, FileShare, FileStream

        handle = FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            getattr(FileShare, "None"),
            4096,
            FileOptions.DeleteOnClose,
        )
        try:
            yield
        finally:
            handle.Dispose()
    else:
        fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
        try:
            yield
        finally:
            os.close(fd)
            os.remove(path)


def _publish(path, original, data):
    temp = path + "." + uuid.uuid4().hex + ".tmp"
    with _guard(path + ".pyrevit-writing"):
        try:
            with open(temp, "wb") as stream:
                stream.write(data)
            if _read(path) != original:
                raise ValueError(
                    "Keynote file changed. Refresh (F5) and reapply your edit."
                )
            if hasattr(os, "replace"):
                os.replace(temp, path)
            else:
                from System.IO import File

                File.Replace(temp, path, None)
        finally:
            if os.path.exists(temp):
                os.remove(temp)


class PlainKeynotes(object):
    """Stage each edit in memory until END. Never republish a stale snapshot."""

    def __init__(self, path, sidecar, connect):
        self.path = path
        self.sidecar = sidecar
        self._pending = None
        self.reload()
        self._locks = connect(sidecar)
        self.ConnectionId = self._locks.ConnectionId

    def export_snapshot(self):
        """Read disk without advancing the open editor's stale-write baseline."""
        snapshot = copy(self)
        snapshot._pending = None
        snapshot.reload()
        return snapshot

    def reload(self):
        if self._pending is not None:
            return
        raw = _read(self.path)
        bom, encoding, text = _decode(raw)
        _validate_plain(text)
        rows = []
        seen = set()
        for n, line in enumerate(re.findall(r"[^\r\n]*(?:\r\n|\r|\n|$)", text), 1):
            if not line:
                continue
            body = line.rstrip("\r\n")
            key = None
            if body.strip() and not body.lstrip().startswith("#"):
                fields = body.split("\t")
                key = fields[0]
                if len(fields) > 3 or not key.strip() or key in seen:
                    raise ValueError(
                        "Invalid or duplicate keynote on line {}".format(n)
                    )
                seen.add(key)
            rows.append((key, line))
        self._original, self._bom, self._encoding = raw, bom, encoding
        newline = re.search(r"\r\n|\r|\n", text)
        self._newline = newline.group() if newline else "\r\n"
        self._rows = rows

    def ReadLocks(self):
        return self._locks.ReadLocks()

    def BEGIN(self, db, table=None, key=None):
        try:
            self._locks.BEGIN(db, table, key)
        except Exception:
            self._pending = None
            self._locks.END()
            raise
        if self._pending is None:
            self._pending = list(self._rows)

    def abort(self):
        if self._pending is not None:
            self._pending = None
            self._locks.END()

    def END(self):
        if self._pending is None:
            return
        try:
            if self._pending != self._rows:
                data = self._bom + "".join(line for _, line in self._pending).encode(
                    self._encoding
                )
                _publish(self.path, self._original, data)
                self._original, self._rows = data, self._pending
        finally:
            self.abort()

    def Dispose(self):
        try:
            self.abort()
        finally:
            self._locks.Dispose()

    @staticmethod
    def _fields(line):
        return (line.rstrip("\r\n").split("\t") + ["", ""])[:3]

    def ReadAllRecords(self, db, table):
        result = []
        for key, line in self._rows:
            if key is None:
                continue
            key, text, parent = self._fields(line)
            if parent and table == "keynotes":
                result.append(
                    dict(keynote_key=key, keynote_text=text, parent_key=parent)
                )
            elif not parent and table == "categories":
                result.append(dict(cat_key=key, cat_title=text))
        return result

    def InsertRecord(self, db, table, key, values):
        self._edit(db, table, key, dict(values), insert=True)

    def UpdateRecord(self, db, table, key, values):
        self._edit(db, table, key, dict(values))

    def DropRecord(self, db, table, key):
        self._edit(db, table, key, None)

    def _edit(self, db, table, key, values, insert=False):
        single = self._pending is None
        if single:
            self.BEGIN(db, table, key)
        try:
            self._change(table, key, values, insert)
            if single:
                self.END()
        except Exception:
            if single:
                self.abort()
            raise

    def _change(self, table, key, values, insert):
        rows = self._pending
        index = next((i for i, row in enumerate(rows) if row[0] == key), None)
        if insert and index is not None:
            raise ValueError("Duplicate key: {}".format(key))
        if not insert and index is None:
            raise ValueError("Missing key: {}".format(key))
        text, parent, ending = "", "", self._newline
        if not insert:
            line = rows[index][1]
            _, text, parent = self._fields(line)
            if bool(parent) != (table == "keynotes"):
                raise ValueError("Key belongs to another table.")
            if values is None:
                del rows[index]
                return
            ending = line[len(line.rstrip("\r\n")) :]
        new_key = values.get("cat_key", values.get("keynote_key", key))
        if not new_key.strip() or new_key.lstrip().startswith("#"):
            raise ValueError("Invalid keynote key.")
        if new_key != key and any(row[0] == new_key for row in rows):
            raise ValueError("Duplicate key: {}".format(new_key))
        fields = [new_key, values.get("cat_title", values.get("keynote_text", text))]
        if table == "keynotes":
            fields.append(values.get("parent_key", parent))
            if not fields[-1]:
                raise ValueError("A keynote needs a parent.")
        if any(re.search(r"[\t\r\n\x00]", field) for field in fields):
            raise ValueError("Tabs and line breaks are not allowed in keynote fields.")
        record = (new_key, "\t".join(fields) + ending)
        if insert:
            if rows and not rows[-1][1].endswith(("\r", "\n")):
                rows[-1] = (rows[-1][0], rows[-1][1] + self._newline)
            rows.append(record)
        else:
            rows[index] = record
