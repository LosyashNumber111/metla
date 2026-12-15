package com.metla.cleaner;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileNotFoundException;
import java.io.IOException;

/** Read-only provider so Open/Share can hand shared-storage files to other apps (no androidx FileProvider). */
public class FilesProvider extends ContentProvider {
    static final String AUTH = "com.metla.cleaner.files";

    static Uri uri(File f) {
        return new Uri.Builder().scheme("content").authority(AUTH).path(f.getAbsolutePath()).build();
    }

    private static File file(Uri u) throws FileNotFoundException {
        File f = new File(u.getPath());
        try {
            String r = Scanner.rel(Scanner.ROOT.getCanonicalPath(), f.getCanonicalPath());
            if (r != null && !r.isEmpty() && !Scanner.under(r, "Android/data") && !Scanner.under(r, "Android/obb") && f.isFile())
                return f;
        } catch (IOException ignored) { }
        throw new FileNotFoundException(u.toString());
    }

    @Override public boolean onCreate() { return true; }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (!"r".equals(mode)) throw new FileNotFoundException("read-only");
        return ParcelFileDescriptor.open(file(uri), ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override public String getType(Uri uri) {
        return Ui.mime(new File(uri.getPath()));
    }

    @Override public Cursor query(Uri uri, String[] proj, String sel, String[] args, String order) {
        File f;
        try { f = file(uri); } catch (FileNotFoundException e) { return null; }
        MatrixCursor c = new MatrixCursor(new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE});
        c.addRow(new Object[]{f.getName(), f.length()});
        return c;
    }

    @Override public Uri insert(Uri uri, ContentValues v) { throw new UnsupportedOperationException(); }
    @Override public int delete(Uri uri, String s, String[] a) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues v, String s, String[] a) { throw new UnsupportedOperationException(); }
}
