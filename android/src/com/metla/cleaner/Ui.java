package com.metla.cleaner;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ActivityNotFoundException;
import android.content.Context;
import android.content.Intent;
import android.content.res.TypedArray;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;
import android.text.format.Formatter;
import android.view.Gravity;
import android.view.View;
import android.webkit.MimeTypeMap;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

final class Ui {
    static final ExecutorService BG = Executors.newFixedThreadPool(2);
    static final Handler MAIN = new Handler(Looper.getMainLooper());
    static final String SITE = "https://metla-cleaners.web.app";
    static final String DONATE = "https://dalink.to/dokkitheone";

    static int dp(Context c, float v) {
        return Math.round(v * c.getResources().getDisplayMetrics().density);
    }

    static String size(Context c, long b) {
        return Formatter.formatShortFileSize(c, b);
    }

    static int attrColor(Context c, int attr) {
        TypedArray a = c.obtainStyledAttributes(new int[]{attr});
        int col = a.getColor(0, 0xff888888);
        a.recycle();
        return col;
    }

    static int attrRes(Context c, int attr) {
        TypedArray a = c.obtainStyledAttributes(new int[]{attr});
        int r = a.getResourceId(0, 0);
        a.recycle();
        return r;
    }

    static LinearLayout vbox(Context c, int padDp) {
        LinearLayout l = new LinearLayout(c);
        l.setOrientation(LinearLayout.VERTICAL);
        int p = dp(c, padDp);
        l.setPadding(p, p, p, p);
        return l;
    }

    static TextView text(Context c, CharSequence s, float sp, boolean secondary) {
        TextView t = new TextView(c);
        t.setText(s);
        t.setTextSize(sp);
        if (secondary) t.setTextColor(attrColor(c, android.R.attr.textColorSecondary));
        return t;
    }

    static Button button(Context c, CharSequence s, boolean colored, View.OnClickListener l) {
        Button b = colored ? new Button(c, null, 0, android.R.style.Widget_Material_Button_Colored)
                : new Button(c, null, 0, android.R.style.Widget_Material_Button_Borderless_Colored);
        b.setText(s);
        b.setOnClickListener(l);
        return b;
    }

    static LinearLayout.LayoutParams matchWrap(int topMarginDp, Context c) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(c, topMarginDp);
        return lp;
    }

    static void toast(Context c, CharSequence s) {
        Toast.makeText(c, s, Toast.LENGTH_SHORT).show();
    }

    static void openUrl(Activity a, String url) {
        try {
            a.startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url)));
        } catch (ActivityNotFoundException e) {
            toast(a, url);
        }
    }

    /** Every deletion goes through this dialog: count and size are always shown. */
    static void confirmDelete(Activity a, int count, long bytes, Runnable onYes) {
        if (count == 0) { toast(a, a.getString(R.string.nothing_selected)); return; }
        new AlertDialog.Builder(a)
                .setTitle(R.string.confirm_title)
                .setMessage(a.getString(R.string.confirm_msg, count, size(a, bytes)))
                .setNegativeButton(R.string.cancel, null)
                .setPositiveButton(R.string.delete, (d, w) -> onYes.run())
                .show();
    }

    static void reportDeleted(Context c, long[] res) {
        String s = c.getString(R.string.cleaned, size(c, res[0]));
        if (res[1] > 0) s += "\n" + c.getString(R.string.delete_failed, (int) res[1]);
        Toast.makeText(c, s, Toast.LENGTH_LONG).show();
    }

    static String mime(File f) {
        String n = f.getName();
        int dot = n.lastIndexOf('.');
        String m = dot < 0 ? null : MimeTypeMap.getSingleton().getMimeTypeFromExtension(n.substring(dot + 1).toLowerCase());
        return m != null ? m : "application/octet-stream";
    }

    static void open(Activity a, File f) {
        Intent i = new Intent(Intent.ACTION_VIEW).setDataAndType(FilesProvider.uri(f), mime(f))
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        try { a.startActivity(i); } catch (ActivityNotFoundException e) { toast(a, a.getString(R.string.cant_open)); }
    }

    static void share(Activity a, File f) {
        Intent i = new Intent(Intent.ACTION_SEND).setType(mime(f)).putExtra(Intent.EXTRA_STREAM, FilesProvider.uri(f))
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        try { a.startActivity(Intent.createChooser(i, a.getString(R.string.share))); }
        catch (ActivityNotFoundException e) { toast(a, a.getString(R.string.cant_open)); }
    }

    static TextView emptyView(Context c, CharSequence s) {
        TextView t = text(c, s, 16, true);
        t.setGravity(Gravity.CENTER);
        int p = dp(c, 32);
        t.setPadding(p, p, p, p);
        return t;
    }
}
