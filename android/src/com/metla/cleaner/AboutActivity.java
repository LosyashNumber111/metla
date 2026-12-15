package com.metla.cleaner;

import android.app.Activity;
import android.content.SharedPreferences;
import android.os.Bundle;
import android.view.Gravity;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

/** Settings and about: version, links, old-media threshold. */
public class AboutActivity extends Activity {
    private static final int[] DAYS = {7, 30, 90, 180, 365};

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        LinearLayout v = Ui.vbox(this, 24);
        v.setGravity(Gravity.CENTER_HORIZONTAL);
        ImageView icon = new ImageView(this);
        icon.setImageResource(R.mipmap.ic_launcher);
        v.addView(icon, new LinearLayout.LayoutParams(Ui.dp(this, 96), Ui.dp(this, 96)));
        TextView name = Ui.text(this, getString(R.string.app_name), 24, false);
        v.addView(name, new LinearLayout.LayoutParams(-2, -2));
        String ver = "1.0";
        try { ver = getPackageManager().getPackageInfo(getPackageName(), 0).versionName; } catch (Exception ignored) { }
        v.addView(Ui.text(this, getString(R.string.version, ver), 14, true), new LinearLayout.LayoutParams(-2, -2));
        TextView about = Ui.text(this, getString(R.string.about_text), 15, true);
        about.setGravity(Gravity.CENTER);
        v.addView(about, Ui.matchWrap(16, this));

        v.addView(Ui.button(this, getString(R.string.donate), true, x -> Ui.openUrl(this, Ui.DONATE)), Ui.matchWrap(24, this));
        v.addView(Ui.button(this, getString(R.string.website), false, x -> Ui.openUrl(this, Ui.SITE)), Ui.matchWrap(4, this));

        Button days = Ui.button(this, "", false, null);
        SharedPreferences prefs = getSharedPreferences("metla", MODE_PRIVATE);
        days.setText(getString(R.string.old_days, MainActivity.oldDays(this)));
        days.setOnClickListener(x -> {
            int cur = MainActivity.oldDays(this), next = DAYS[0];
            for (int i = 0; i < DAYS.length - 1; i++) if (DAYS[i] == cur) next = DAYS[i + 1];
            prefs.edit().putInt("old_days", next).apply();
            days.setText(getString(R.string.old_days, next));
        });
        v.addView(days, Ui.matchWrap(16, this));

        ScrollView sv = new ScrollView(this);
        sv.addView(v);
        setContentView(sv);
    }
}
