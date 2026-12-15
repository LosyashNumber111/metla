package com.metla.cleaner;

import android.Manifest;
import android.content.Context;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.Environment;
import android.os.SystemClock;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.file.Files;
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.regex.Pattern;

/** File scanning and deletion. Results live in static state so every screen sees the same scan. */
final class Scanner {
    static final int JUNK = 0, LARGE = 1, DUPES = 2, OLD = 3, OWN = 4, COUNT = 5;
    static final long LARGE_BYTES = 50L * 1024 * 1024;

    static final class Item {
        final File file;
        final long size;
        final int label;
        final String note; // DUPES: path of the original that is kept
        final boolean dir;
        boolean selected;

        Item(File file, long size, int label, String note, boolean selected) {
            this.file = file; this.size = size; this.label = label; this.note = note;
            this.selected = selected; this.dir = file.isDirectory();
        }
    }

    @SuppressWarnings("unchecked")
    static final List<Item>[] results = new List[COUNT];
    static volatile boolean scanning, scanned, fileAccess;
    static volatile String status = "";

    static final File ROOT = Environment.getExternalStorageDirectory();
    private static final Pattern PKG = Pattern.compile("[a-zA-Z]\\w*(\\.[a-zA-Z]\\w*)+");
    private static final Set<String> STD_DIRS = new HashSet<>(Arrays.asList("Alarms", "Android", "Audiobooks",
            "DCIM", "Documents", "Download", "Movies", "Music", "Notifications", "Pictures", "Podcasts",
            "Recordings", "Ringtones", "Telegram", "WhatsApp"));
    private static final String[] DUPE_ROOTS = {"DCIM", "Pictures", "Download", "Documents", "Movies", "Music",
            "Telegram", "WhatsApp", "Android/media/com.whatsapp", "Android/media/org.telegram.messenger"};
    private static final String[] OLD_ROOTS = {"DCIM/Screenshots", "Pictures/Screenshots", "Telegram",
            "WhatsApp/Media", "Android/media/com.whatsapp/WhatsApp/Media", "Android/media/org.telegram.messenger"};

    static {
        for (int i = 0; i < COUNT; i++) results[i] = new ArrayList<>();
    }

    static boolean hasFileAccess(Context c) {
        if (Build.VERSION.SDK_INT >= 30) return Environment.isExternalStorageManager();
        return c.checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED;
    }

    /** Path relative to root, "" for root itself, null if outside. */
    static String rel(String root, String p) {
        if (p.equals(root)) return "";
        return p.startsWith(root + "/") ? p.substring(root.length() + 1) : null;
    }

    static boolean under(String rel, String dir) {
        return rel.equalsIgnoreCase(dir) || rel.regionMatches(true, 0, dir + "/", 0, dir.length() + 1);
    }

    private static boolean inAny(String rel, String[] dirs) {
        for (String d : dirs) if (under(rel, d)) return true;
        return false;
    }

    /** Trust boundary for every delete: shared storage minus Android/data|obb and top-level folders, or our own cache. */
    static boolean isSafe(Context c, File f) {
        try {
            String p = f.getCanonicalPath();
            for (File own : new File[]{c.getCacheDir(), c.getExternalCacheDir()}) {
                if (own != null) {
                    String r = rel(own.getCanonicalPath(), p);
                    if (r != null && !r.isEmpty()) return true;
                }
            }
            String r = rel(ROOT.getCanonicalPath(), p);
            return r != null && !r.isEmpty() && !STD_DIRS.contains(r)
                    && !under(r, "Android/data") && !under(r, "Android/obb")
                    && !r.equalsIgnoreCase("Android/media");
        } catch (IOException e) {
            return false;
        }
    }

    static long dirSize(File f) {
        if (!f.isDirectory()) return f.length();
        long s = 0;
        File[] k = f.listFiles();
        if (k != null) for (File x : k) s += dirSize(x);
        return s;
    }

    /** Runs on a worker thread. progress is called (throttled) from that thread. */
    @SuppressWarnings("unchecked")
    static void scan(Context c, int oldDays, Runnable progress) {
        List<Item>[] r = new List[COUNT];
        for (int i = 0; i < COUNT; i++) r[i] = new ArrayList<>();
        fileAccess = hasFileAccess(c);
        if (fileAccess && ROOT.canRead()) {
            Walk w = new Walk(c, r, System.currentTimeMillis() - oldDays * 86400000L, progress);
            w.dir(ROOT, "");
            w.dupes();
        }
        for (File own : new File[]{c.getCacheDir(), c.getExternalCacheDir()}) {
            File[] k = own == null ? null : own.listFiles();
            if (k != null) for (File x : k) r[OWN].add(new Item(x, dirSize(x), R.string.cat_own, null, true));
        }
        synchronized (results) {
            System.arraycopy(r, 0, results, 0, COUNT);
        }
        scanned = true;
    }

    private static final class Walk {
        final Context c;
        final PackageManager pm;
        final List<Item>[] r;
        final long cutoff;
        final Runnable progress;
        final Map<Long, List<File>> bySize = new HashMap<>();
        long lastTick;

        Walk(Context c, List<Item>[] r, long cutoff, Runnable progress) {
            this.c = c; this.pm = c.getPackageManager(); this.r = r; this.cutoff = cutoff; this.progress = progress;
        }

        void tick(String s) {
            long now = SystemClock.uptimeMillis();
            if (now - lastTick > 120) { lastTick = now; status = s; progress.run(); }
        }

        boolean installed(String pkg) {
            try { pm.getPackageInfo(pkg, 0); return true; } catch (PackageManager.NameNotFoundException e) { return false; }
        }

        /** Returns true if the subtree has no files and the parent may report it as one empty folder. */
        boolean dir(File d, String rel) {
            File[] kids = d.listFiles();
            if (kids == null) return false; // unreadable: never report as empty
            tick(rel.isEmpty() ? "/" : rel);
            boolean empty = true;
            List<File> emptyKids = new ArrayList<>();
            for (File k : kids) {
                String kr = rel.isEmpty() ? k.getName() : rel + "/" + k.getName();
                if (k.isDirectory()) {
                    if (special(k, kr)) empty = false;
                    else if (dir(k, kr)) emptyKids.add(k);
                    else empty = false;
                } else {
                    empty = false;
                    file(k, kr);
                }
            }
            boolean protectedDir = rel.isEmpty() || STD_DIRS.contains(rel) || rel.equalsIgnoreCase("Android/media");
            boolean reportUp = empty && !protectedDir;
            if (!reportUp) for (File e : emptyKids) r[JUNK].add(new Item(e, 0, R.string.j_empty, null, true));
            return reportUp;
        }

        /** Folders handled as a whole (or skipped). Returns true if consumed. */
        boolean special(File k, String kr) {
            if (under(kr, "Android/data") || under(kr, "Android/obb")) return true; // never touch other apps' private data
            String name = k.getName();
            if (kr.equalsIgnoreCase("DCIM/.thumbnails") || kr.equalsIgnoreCase("Pictures/.thumbnails")) {
                long s = dirSize(k);
                if (s > 0) r[JUNK].add(new Item(k, s, R.string.j_thumbs, null, true));
                return true;
            }
            String parent = kr.substring(0, Math.max(0, kr.lastIndexOf('/')));
            boolean rootLevel = !kr.contains("/");
            if ((parent.equals("Android/media") || (rootLevel && !STD_DIRS.contains(name)))
                    && PKG.matcher(name).matches() && !installed(name)) {
                // heuristic: folder named like a package that is not installed; never pre-selected
                r[JUNK].add(new Item(k, dirSize(k), R.string.j_leftover, null, false));
                return true;
            }
            if (name.equalsIgnoreCase("cache") && parent.startsWith("Android/media/") && parent.indexOf('/', 14) < 0) {
                long s = dirSize(k);
                if (s > 0) r[JUNK].add(new Item(k, s, R.string.j_media_cache, null, true));
                return true;
            }
            return false;
        }

        void file(File k, String kr) {
            long len = k.length();
            String n = k.getName().toLowerCase();
            if (n.endsWith(".tmp") || n.endsWith(".log")) r[JUNK].add(new Item(k, len, R.string.j_tmp, null, true));
            else if (under(kr, "Download") && n.endsWith(".apk")) r[JUNK].add(new Item(k, len, R.string.j_apk, null, true));
            if (len > LARGE_BYTES) r[LARGE].add(new Item(k, len, 0, null, false));
            if (len > 0 && inAny(kr, DUPE_ROOTS)) {
                List<File> l = bySize.get(len);
                if (l == null) bySize.put(len, l = new ArrayList<>());
                l.add(k);
            }
            if (inAny(kr, OLD_ROOTS) && !n.startsWith(".") && k.lastModified() < cutoff)
                r[OLD].add(new Item(k, len, 0, null, false)); // reviewable only, never pre-selected
        }

        void dupes() {
            for (List<File> same : bySize.values()) {
                if (same.size() < 2) continue;
                Map<String, List<File>> byHash = new HashMap<>();
                for (File f : same) {
                    tick(f.getName());
                    String h = hash(f);
                    if (h == null) continue;
                    List<File> l = byHash.get(h);
                    if (l == null) byHash.put(h, l = new ArrayList<>());
                    l.add(f);
                }
                for (List<File> g : byHash.values()) {
                    if (g.size() < 2) continue;
                    g.sort((a, b) -> Long.compare(a.lastModified(), b.lastModified()));
                    String orig = g.get(0).getAbsolutePath(); // oldest copy is kept
                    for (int i = 1; i < g.size(); i++)
                        r[DUPES].add(new Item(g.get(i), g.get(i).length(), R.string.d_copy, orig, true));
                }
            }
        }
    }

    // shortcut: full MD5 of every same-size candidate; add a head-hash prefilter if big-video scans get slow
    static String hash(File f) {
        try (InputStream in = new FileInputStream(f)) {
            MessageDigest md = MessageDigest.getInstance("MD5");
            byte[] buf = new byte[65536];
            for (int n; (n = in.read(buf)) > 0; ) md.update(buf, 0, n);
            StringBuilder sb = new StringBuilder();
            for (byte b : md.digest()) sb.append(String.format("%02x", b));
            return sb.toString();
        } catch (Exception e) {
            return null;
        }
    }

    /**
     * Selected items, de-duplicated by path. A duplicate copy is dropped when its original is itself
     * selected; delete() refuses a copy whose original is gone, so at least one copy always survives.
     */
    static Collection<Item> selected(List<List<Item>> lists) {
        Map<String, Item> m = new LinkedHashMap<>();
        for (List<Item> l : lists) for (Item it : l) if (it.selected) m.put(it.file.getAbsolutePath(), it);
        Map<String, Item> out = new LinkedHashMap<>();
        for (Item it : m.values()) {
            if (it.note != null && m.containsKey(it.note)) continue;
            out.put(it.file.getAbsolutePath(), it);
        }
        return out.values();
    }

    static long sum(Collection<Item> items) {
        long s = 0;
        for (Item it : items) s += it.size;
        return s;
    }

    /** Worker thread. Returns {freedBytes, failedCount}. */
    static long[] delete(Context c, Collection<Item> items) {
        long freed = 0, failed = 0;
        for (Item it : items) {
            if (!it.file.exists()) continue;
            // the last copy of a file is never deleted, whoever calls us
            if (it.note != null && !new File(it.note).exists()) { failed++; continue; }
            if (!isSafe(c, it.file)) { failed++; continue; }
            boolean keepDir = it.label == R.string.j_thumbs || it.label == R.string.j_media_cache;
            // "empty folder" items: remove only empty dirs, files that appeared since the scan stay
            boolean ok = it.label == R.string.j_empty ? rmEmptyDirs(it.file) : keepDir ? rmChildren(it.file) : rm(it.file);
            if (ok) freed += it.size; else failed++;
        }
        prune();
        return new long[]{freed, failed};
    }

    private static boolean rmChildren(File d) {
        boolean ok = true;
        File[] k = d.listFiles();
        if (k != null) for (File x : k) ok &= rm(x);
        return ok;
    }

    private static boolean rmEmptyDirs(File d) {
        File[] k = d.listFiles();
        if (k != null) for (File x : k) if (x.isDirectory() && !Files.isSymbolicLink(x.toPath())) rmEmptyDirs(x);
        return d.delete() || !d.exists();
    }

    private static boolean rm(File f) {
        if (f.isDirectory() && !Files.isSymbolicLink(f.toPath())) rmChildren(f);
        return f.delete() || !f.exists();
    }

    /** Drop items whose files are gone, and duplicate copies whose original is gone. */
    static void prune() {
        synchronized (results) {
            for (List<Item> l : results) {
                List<Item> keep = new ArrayList<>();
                for (Item it : l) {
                    boolean gone = it.label == R.string.j_thumbs || it.label == R.string.j_media_cache
                            ? dirSize(it.file) == 0 : !it.file.exists();
                    if (!gone && (it.note == null || new File(it.note).exists())) keep.add(it);
                }
                l.clear();
                l.addAll(keep);
            }
        }
    }
}
