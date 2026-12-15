package com.metla.cleaner;

import android.Manifest;
import android.app.Activity;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.StatFs;
import android.provider.Settings;
import android.view.Gravity;
import android.view.Menu;
import android.view.MenuItem;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.Arrays;
import java.util.Collection;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

public class MainActivity extends Activity {
    /** Current instance; worker callbacks render through it so a recreated activity still gets updates. */
    static MainActivity live;
    static boolean permSkipped;
    static volatile boolean deleting;

    private View home, perm, current;
    private RingView ring;
    private TextView storage, summary, status;
    private ProgressBar bar;
    private Button scanBtn, cleanBtn;
    private LinearLayout cats;

    static int oldDays(Context c) {
        return c.getSharedPreferences("metla", MODE_PRIVATE).getInt("old_days", 30);
    }

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        live = this;
        home = buildHome();
        perm = buildPerm();
    }

    @Override protected void onDestroy() {
        if (live == this) live = null;
        super.onDestroy();
    }

    @Override protected void onResume() {
        super.onResume();
        updateContent();
    }

    private void updateContent() {
        View want = !Scanner.hasFileAccess(this) && !permSkipped ? perm : home;
        if (want != current) setContentView(current = want);
        render();
    }

    @Override public boolean onCreateOptionsMenu(Menu m) {
        m.add(0, 1, 0, R.string.about).setShowAsAction(MenuItem.SHOW_AS_ACTION_IF_ROOM);
        return true;
    }

    @Override public boolean onOptionsItemSelected(MenuItem i) {
        if (i.getItemId() != 1) return super.onOptionsItemSelected(i);
        startActivity(new Intent(this, AboutActivity.class));
        return true;
    }

    private View buildHome() {
        LinearLayout v = Ui.vbox(this, 16);
        v.setGravity(Gravity.CENTER_HORIZONTAL);
        ring = new RingView(this);
        v.addView(ring);
        storage = Ui.text(this, "", 14, true);
        storage.setGravity(Gravity.CENTER);
        v.addView(storage, Ui.matchWrap(8, this));

        scanBtn = Ui.button(this, getString(R.string.scan), true, x -> scan());
        scanBtn.setTextSize(18);
        scanBtn.setMinHeight(Ui.dp(this, 56));
        v.addView(scanBtn, Ui.matchWrap(16, this));

        bar = new ProgressBar(this, null, 0, android.R.style.Widget_Material_ProgressBar_Horizontal);
        bar.setIndeterminate(true);
        v.addView(bar, Ui.matchWrap(8, this));
        status = Ui.text(this, "", 12, true);
        status.setSingleLine(true);
        status.setEllipsize(android.text.TextUtils.TruncateAt.MIDDLE);
        v.addView(status, Ui.matchWrap(0, this));

        summary = Ui.text(this, "", 15, false);
        summary.setGravity(Gravity.CENTER);
        v.addView(summary, Ui.matchWrap(12, this));

        cats = new LinearLayout(this);
        cats.setOrientation(LinearLayout.VERTICAL);
        v.addView(cats, Ui.matchWrap(8, this));

        cleanBtn = Ui.button(this, getString(R.string.clean), true, x -> clean());
        cleanBtn.setMinHeight(Ui.dp(this, 52));
        v.addView(cleanBtn, Ui.matchWrap(16, this));

        ScrollView sv = new ScrollView(this);
        sv.addView(v);
        return sv;
    }

    private View buildPerm() {
        LinearLayout v = Ui.vbox(this, 24);
        v.setGravity(Gravity.CENTER_HORIZONTAL);
        ImageView icon = new ImageView(this);
        icon.setImageResource(R.mipmap.ic_launcher);
        v.addView(icon, new LinearLayout.LayoutParams(Ui.dp(this, 96), Ui.dp(this, 96)));
        TextView t = Ui.text(this, getString(R.string.perm_title), 22, false);
        t.setGravity(Gravity.CENTER);
        v.addView(t, Ui.matchWrap(16, this));
        v.addView(Ui.text(this, getString(R.string.perm_text), 15, true), Ui.matchWrap(12, this));
        v.addView(Ui.button(this, getString(R.string.perm_grant), true, x -> grant()), Ui.matchWrap(24, this));
        v.addView(Ui.button(this, getString(R.string.perm_skip), false, x -> { permSkipped = true; updateContent(); }),
                Ui.matchWrap(4, this));
        ScrollView sv = new ScrollView(this);
        sv.addView(v);
        return sv;
    }

    private void grant() {
        if (Build.VERSION.SDK_INT >= 30) {
            try {
                startActivity(new Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                        Uri.parse("package:" + getPackageName())));
            } catch (Exception e) {
                try { startActivity(new Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)); }
                catch (Exception e2) { permSkipped = true; updateContent(); }
            }
        } else {
            // after "Don't ask again" the system dialog no longer shows: send the user to app settings
            android.content.SharedPreferences sp = getSharedPreferences("metla", MODE_PRIVATE);
            if (!shouldShowRequestPermissionRationale(Manifest.permission.WRITE_EXTERNAL_STORAGE) && sp.getBoolean("asked", false)) {
                startActivity(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + getPackageName())));
                return;
            }
            sp.edit().putBoolean("asked", true).apply();
            requestPermissions(new String[]{Manifest.permission.READ_EXTERNAL_STORAGE,
                    Manifest.permission.WRITE_EXTERNAL_STORAGE}, 1);
        }
    }

    @Override public void onRequestPermissionsResult(int code, String[] p, int[] res) {
        if (res.length == 0 || res[res.length - 1] != PackageManager.PERMISSION_GRANTED) permSkipped = true;
        updateContent();
    }

    static void renderLive() {
        if (live != null) live.render();
    }

    void render() {
        if (current != home) return;
        StatFs fs = new StatFs(Environment.getDataDirectory().getPath());
        long total = fs.getTotalBytes(), free = fs.getAvailableBytes(), used = total - free;
        ring.setFraction(total > 0 ? (float) used / total : 0);
        storage.setText(getString(R.string.storage_line, Ui.size(this, used), Ui.size(this, total), Ui.size(this, free)));
        ring.setContentDescription(storage.getText());

        boolean busy = Scanner.scanning || deleting;
        scanBtn.setEnabled(!busy);
        bar.setVisibility(busy ? View.VISIBLE : View.GONE);
        status.setVisibility(Scanner.scanning ? View.VISIBLE : View.GONE);
        status.setText(getString(R.string.scanning, Scanner.status));

        cats.removeAllViews();
        long found = 0, selBytes = 0;
        int selCount = 0;
        synchronized (Scanner.results) {
            if (Scanner.scanned) {
                Set<String> seen = new HashSet<>();
                for (List<Scanner.Item> l : Scanner.results)
                    for (Scanner.Item it : l) if (seen.add(it.file.getAbsolutePath())) found += it.size;
                Collection<Scanner.Item> sel = Scanner.selected(Arrays.asList(Scanner.results));
                selCount = sel.size();
                selBytes = Scanner.sum(sel);
            }
            for (int cat = 0; cat < Scanner.COUNT; cat++) cats.addView(catRow(cat, busy));
        }
        cats.addView(appsRow());
        summary.setText(Scanner.scanned ? getString(R.string.found, Ui.size(this, found), Ui.size(this, selBytes))
                : getString(R.string.scan_hint));
        cleanBtn.setVisibility(Scanner.scanned ? View.VISIBLE : View.GONE);
        cleanBtn.setEnabled(!busy && selCount > 0);
        cleanBtn.setText(selCount > 0 ? getString(R.string.clean) + " · " + Ui.size(this, selBytes) : getString(R.string.clean));
    }

    private String catTitle(int cat) {
        switch (cat) {
            case Scanner.JUNK: return getString(R.string.cat_junk);
            case Scanner.LARGE: return getString(R.string.cat_large);
            case Scanner.DUPES: return getString(R.string.cat_dupes);
            case Scanner.OLD: return getString(R.string.cat_old, oldDays(this));
            default: return getString(R.string.cat_own);
        }
    }

    private View catRow(int cat, boolean busy) {
        List<Scanner.Item> items = Scanner.results[cat];
        long s = 0;
        boolean any = false;
        for (Scanner.Item it : items) { s += it.size; any |= it.selected; }
        boolean noAccess = Scanner.scanned && !Scanner.fileAccess && cat != Scanner.OWN;
        String sub = !Scanner.scanned ? "—" : noAccess ? getString(R.string.no_access_cat)
                : items.isEmpty() ? getString(R.string.empty) : getString(R.string.items_size, items.size(), Ui.size(this, s));

        CheckBox cb = new CheckBox(this);
        cb.setChecked(any);
        cb.setEnabled(!busy && !items.isEmpty());
        cb.setContentDescription(catTitle(cat));
        cb.setOnClickListener(x -> {
            for (Scanner.Item it : items) it.selected = cb.isChecked();
            render();
        });
        View row = row(cb, catTitle(cat), sub);
        row.setOnClickListener(x -> {
            if (noAccess) { permSkipped = false; updateContent(); }
            else if (Scanner.scanned && !busy) startActivity(new Intent(this, DetailActivity.class).putExtra("cat", cat)
                    .putExtra("title", catTitle(cat)));
        });
        return row;
    }

    private View appsRow() {
        View row = row(null, getString(R.string.cat_apps), getString(R.string.cat_apps_sub));
        row.setOnClickListener(x -> startActivity(new Intent(this, AppsActivity.class)));
        return row;
    }

    private View row(View lead, String title, String sub) {
        LinearLayout r = new LinearLayout(this);
        r.setGravity(Gravity.CENTER_VERTICAL);
        int p = Ui.dp(this, 8);
        r.setPadding(0, p, 0, p);
        r.setMinimumHeight(Ui.dp(this, 56));
        r.setBackgroundResource(Ui.attrRes(this, android.R.attr.selectableItemBackground));
        if (lead != null) r.addView(lead);
        else r.addView(new View(this), new LinearLayout.LayoutParams(Ui.dp(this, 32), 1));
        LinearLayout texts = new LinearLayout(this);
        texts.setOrientation(LinearLayout.VERTICAL);
        texts.setPadding(Ui.dp(this, 8), 0, 0, 0);
        texts.addView(Ui.text(this, title, 16, false));
        texts.addView(Ui.text(this, sub, 13, true));
        r.addView(texts, new LinearLayout.LayoutParams(0, -2, 1));
        r.addView(Ui.text(this, "›", 24, true));
        return r;
    }

    private void scan() {
        if (Scanner.scanning) return;
        Scanner.scanning = true;
        Scanner.status = "";
        render();
        Context app = getApplicationContext();
        int days = oldDays(this);
        Ui.BG.execute(() -> {
            try {
                Scanner.scan(app, days, () -> Ui.MAIN.post(MainActivity::renderLive));
            } finally {
                Scanner.scanning = false;
                Ui.MAIN.post(MainActivity::renderLive);
            }
        });
    }

    private void clean() {
        Collection<Scanner.Item> sel;
        synchronized (Scanner.results) {
            sel = Scanner.selected(Arrays.asList(Scanner.results));
        }
        Context app = getApplicationContext();
        Ui.confirmDelete(this, sel.size(), Scanner.sum(sel), () -> {
            deleting = true;
            render();
            Ui.BG.execute(() -> {
                long[] res = {0, sel.size()};
                try { res = Scanner.delete(app, sel); } catch (RuntimeException ignored) { }
                long[] done = res;
                Ui.MAIN.post(() -> {
                    deleting = false;
                    Ui.reportDeleted(app, done);
                    renderLive();
                });
            });
        });
    }
}
