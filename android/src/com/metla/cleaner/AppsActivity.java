package com.metla.cleaner;

import android.app.Activity;
import android.app.AppOpsManager;
import android.app.usage.StorageStats;
import android.app.usage.StorageStatsManager;
import android.app.usage.UsageStats;
import android.app.usage.UsageStatsManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageManager;
import android.graphics.drawable.Drawable;
import android.net.Uri;
import android.os.Process;
import android.os.storage.StorageManager;
import android.provider.Settings;
import android.text.format.DateFormat;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Map;

/** Installed user apps by cache/data size. Android 6+ forbids clearing other apps' cache, so we open system screens. */
public class AppsActivity extends Activity {
    private static final class App {
        String pkg, name;
        Drawable icon;
        long cache, data, apk, lastUsed;
    }

    private final List<App> apps = new ArrayList<>();
    private BaseAdapter adapter;
    private boolean byTotal;
    private TextView empty;
    private Button sortBtn;
    private int loadId;

    @Override protected void onResume() {
        super.onResume();
        if (hasUsageAccess()) showList(); else showUsageExplain();
    }

    private boolean hasUsageAccess() {
        AppOpsManager ops = (AppOpsManager) getSystemService(APP_OPS_SERVICE);
        @SuppressWarnings("deprecation")
        int mode = ops.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), getPackageName());
        return mode == AppOpsManager.MODE_ALLOWED;
    }

    private void showUsageExplain() {
        adapter = null;
        loadId++; // drop a list load still in flight

        LinearLayout v = Ui.vbox(this, 24);
        v.addView(Ui.text(this, getString(R.string.usage_title), 20, false));
        v.addView(Ui.text(this, getString(R.string.usage_text), 15, true), Ui.matchWrap(12, this));
        v.addView(Ui.button(this, getString(R.string.usage_grant), true, x -> {
            Intent i = new Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS);
            try { startActivity(i.setData(Uri.parse("package:" + getPackageName()))); }
            catch (Exception e) {
                try { startActivity(new Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS)); } catch (Exception ignored) { }
            }
        }), Ui.matchWrap(24, this));
        v.addView(Ui.text(this, getString(R.string.android_limit), 13, true), Ui.matchWrap(24, this));
        v.addView(Ui.button(this, getString(R.string.free_all_cache), false, x -> freeAll()), Ui.matchWrap(8, this));
        setContentView(v);
    }

    private void showList() {
        if (adapter == null) {
            LinearLayout root = Ui.vbox(this, 8);
            root.addView(Ui.text(this, getString(R.string.android_limit), 13, true));
            root.addView(Ui.button(this, getString(R.string.free_all_cache), true, x -> freeAll()), Ui.matchWrap(8, this));
            sortBtn = Ui.button(this, getString(R.string.sort_cache), false, x -> { byTotal = !byTotal; sort(); });
            root.addView(sortBtn);
            ListView list = new ListView(this);
            adapter = new Adapter();
            list.setAdapter(adapter);
            empty = Ui.emptyView(this, getString(R.string.loading));
            root.addView(empty, new LinearLayout.LayoutParams(-1, 0, 1));
            root.addView(list, new LinearLayout.LayoutParams(-1, 0, 1));
            list.setEmptyView(empty);
            setContentView(root);
        }
        load();
    }

    private void freeAll() {
        try {
            startActivity(new Intent(StorageManager.ACTION_MANAGE_STORAGE));
        } catch (Exception e) {
            try { startActivity(new Intent(Settings.ACTION_INTERNAL_STORAGE_SETTINGS)); }
            catch (Exception e2) { Ui.toast(this, getString(R.string.no_storage_manager)); }
        }
    }

    private void load() {
        int id = ++loadId;
        Context app = getApplicationContext();
        Ui.BG.execute(() -> {
            List<App> out = query(app);
            Ui.MAIN.post(() -> {
                if (isDestroyed() || id != loadId) return;
                apps.clear();
                apps.addAll(out);
                empty.setText(R.string.empty);
                sort();
            });
        });
    }

    private static List<App> query(Context c) {
        PackageManager pm = c.getPackageManager();
        StorageStatsManager ssm = (StorageStatsManager) c.getSystemService(STORAGE_STATS_SERVICE);
        UsageStatsManager usm = (UsageStatsManager) c.getSystemService(USAGE_STATS_SERVICE);
        long now = System.currentTimeMillis();
        Map<String, UsageStats> usage = usm.queryAndAggregateUsageStats(now - 365L * 86400000L, now);
        List<App> out = new ArrayList<>();
        for (ApplicationInfo ai : pm.getInstalledApplications(0)) {
            if ((ai.flags & ApplicationInfo.FLAG_SYSTEM) != 0 && (ai.flags & ApplicationInfo.FLAG_UPDATED_SYSTEM_APP) == 0)
                continue;
            App a = new App();
            a.pkg = ai.packageName;
            a.name = String.valueOf(ai.loadLabel(pm));
            a.icon = ai.loadIcon(pm);
            try {
                StorageStats s = ssm.queryStatsForPackage(ai.storageUuid, ai.packageName, Process.myUserHandle());
                a.cache = s.getCacheBytes();
                a.data = s.getDataBytes();
                a.apk = s.getAppBytes();
            } catch (Exception ignored) { } // stays 0 if the system refuses
            UsageStats u = usage == null ? null : usage.get(ai.packageName);
            a.lastUsed = u == null ? 0 : u.getLastTimeUsed();
            out.add(a);
        }
        return out;
    }

    private void sort() {
        sortBtn.setText(byTotal ? R.string.sort_total : R.string.sort_cache);
        apps.sort((x, y) -> byTotal ? Long.compare(y.cache + y.data + y.apk, x.cache + x.data + x.apk)
                : Long.compare(y.cache, x.cache));
        adapter.notifyDataSetChanged();
    }

    private final class Adapter extends BaseAdapter {
        @Override public int getCount() { return apps.size(); }
        @Override public Object getItem(int i) { return apps.get(i); }
        @Override public long getItemId(int i) { return i; }

        @Override public View getView(int pos, View convert, ViewGroup parent) {
            Context c = AppsActivity.this;
            App a = apps.get(pos);
            LinearLayout v = Ui.vbox(c, 8);
            LinearLayout top = new LinearLayout(c);
            top.setGravity(Gravity.CENTER_VERTICAL);
            ImageView icon = new ImageView(c);
            icon.setImageDrawable(a.icon);
            int s = Ui.dp(c, 40);
            top.addView(icon, new LinearLayout.LayoutParams(s, s));
            LinearLayout texts = new LinearLayout(c);
            texts.setOrientation(LinearLayout.VERTICAL);
            texts.setPadding(Ui.dp(c, 12), 0, 0, 0);
            texts.addView(Ui.text(c, a.name, 15, false));
            texts.addView(Ui.text(c, getString(R.string.app_line, Ui.size(c, a.cache), Ui.size(c, a.data), Ui.size(c, a.apk)), 12, true));
            texts.addView(Ui.text(c, a.lastUsed > 0
                    ? getString(R.string.last_used, DateFormat.getDateFormat(c).format(new Date(a.lastUsed)))
                    : getString(R.string.never_used), 12, true));
            top.addView(texts, new LinearLayout.LayoutParams(0, -2, 1));
            v.addView(top);

            LinearLayout actions = new LinearLayout(c);
            actions.setGravity(Gravity.END);
            actions.addView(Ui.button(c, getString(R.string.app_clear_cache), false, x -> launch(
                    new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + a.pkg)))));
            actions.addView(Ui.button(c, getString(R.string.delete), false, x -> launch(
                    new Intent(Intent.ACTION_DELETE, Uri.parse("package:" + a.pkg)))));
            v.addView(actions);
            return v;
        }
    }

    private void launch(Intent i) {
        try { startActivity(i); } catch (Exception e) { Ui.toast(this, getString(R.string.cant_open)); }
    }
}
