package com.metla.cleaner;

import android.app.Activity;
import android.content.Context;
import android.os.Bundle;
import android.text.format.DateFormat;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.BaseAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.Date;
import java.util.List;

/** Items of one category: review, select, open/share/delete. */
public class DetailActivity extends Activity {
    private int cat;
    private final List<Scanner.Item> items = new ArrayList<>();
    private BaseAdapter adapter;
    private Button cleanBtn;
    private boolean busy;

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        cat = getIntent().getIntExtra("cat", 0);
        setTitle(getIntent().getStringExtra("title"));

        LinearLayout root = Ui.vbox(this, 8);
        LinearLayout bar = new LinearLayout(this);
        bar.addView(Ui.button(this, getString(R.string.select_all), false, x -> selectAll(true)));
        bar.addView(Ui.button(this, getString(R.string.select_none), false, x -> selectAll(false)));
        root.addView(bar);

        ListView list = new ListView(this);
        adapter = new Adapter();
        list.setAdapter(adapter);
        TextView empty = Ui.emptyView(this, getString(R.string.empty));
        root.addView(empty, new LinearLayout.LayoutParams(-1, 0, 1));
        root.addView(list, new LinearLayout.LayoutParams(-1, 0, 1));
        list.setEmptyView(empty);

        cleanBtn = Ui.button(this, getString(R.string.clean), true, x -> deleteItems(selected()));
        root.addView(cleanBtn, Ui.matchWrap(8, this));
        setContentView(root);
    }

    @Override protected void onResume() {
        super.onResume();
        reload();
    }

    private void reload() {
        items.clear();
        synchronized (Scanner.results) {
            items.addAll(Scanner.results[cat]);
        }
        adapter.notifyDataSetChanged();
        updateButton();
    }

    private Collection<Scanner.Item> selected() {
        return Scanner.selected(Collections.singletonList(items));
    }

    private void updateButton() {
        Collection<Scanner.Item> sel = selected();
        cleanBtn.setEnabled(!busy && !sel.isEmpty());
        cleanBtn.setText(sel.isEmpty() ? getString(R.string.clean)
                : getString(R.string.clean) + " · " + Ui.size(this, Scanner.sum(sel)));
    }

    private void selectAll(boolean v) {
        for (Scanner.Item it : items) it.selected = v;
        adapter.notifyDataSetChanged();
        updateButton();
    }

    private void deleteItems(Collection<Scanner.Item> sel) {
        Context app = getApplicationContext();
        Ui.confirmDelete(this, sel.size(), Scanner.sum(sel), () -> {
            busy = true;
            updateButton();
            Ui.BG.execute(() -> {
                long[] res = {0, sel.size()};
                try { res = Scanner.delete(app, sel); } catch (RuntimeException ignored) { }
                long[] done = res;
                Ui.MAIN.post(() -> {
                    busy = false;
                    Ui.reportDeleted(app, done);
                    if (!isDestroyed()) reload();
                });
            });
        });
    }

    private final class Adapter extends BaseAdapter {
        @Override public int getCount() { return items.size(); }
        @Override public Object getItem(int i) { return items.get(i); }
        @Override public long getItemId(int i) { return i; }

        @Override public View getView(int pos, View convert, ViewGroup parent) {
            Context c = DetailActivity.this;
            Scanner.Item it = items.get(pos);
            LinearLayout v = Ui.vbox(c, 8);
            LinearLayout top = new LinearLayout(c);
            top.setGravity(Gravity.CENTER_VERTICAL);
            CheckBox cb = new CheckBox(c);
            cb.setChecked(it.selected);
            cb.setContentDescription(it.file.getName());
            cb.setOnClickListener(x -> { it.selected = cb.isChecked(); updateButton(); });
            top.addView(cb);

            LinearLayout texts = new LinearLayout(c);
            texts.setOrientation(LinearLayout.VERTICAL);
            TextView name = Ui.text(c, it.file.getName(), 15, false);
            name.setSingleLine(true);
            texts.addView(name);
            StringBuilder sub = new StringBuilder();
            if (it.label != 0) sub.append(getString(it.label)).append(" · ");
            else if (!it.dir) sub.append(Ui.mime(it.file)).append(" · ");
            sub.append(Ui.size(c, it.size)).append(" · ")
                    .append(DateFormat.getDateFormat(c).format(new Date(it.file.lastModified())));
            sub.append('\n').append(it.note != null ? "= " + it.note : it.file.getParent());
            texts.addView(Ui.text(c, sub, 12, true));
            top.addView(texts, new LinearLayout.LayoutParams(0, -2, 1));
            v.addView(top);

            if (!it.dir) {
                LinearLayout actions = new LinearLayout(c);
                actions.setGravity(Gravity.END);
                actions.addView(Ui.button(c, getString(R.string.open), false, x -> Ui.open(DetailActivity.this, it.file)));
                actions.addView(Ui.button(c, getString(R.string.share), false, x -> Ui.share(DetailActivity.this, it.file)));
                actions.addView(Ui.button(c, getString(R.string.delete), false,
                        x -> deleteItems(Collections.singletonList(it))));
                v.addView(actions);
            }
            return v;
        }
    }
}
