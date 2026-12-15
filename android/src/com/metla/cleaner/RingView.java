package com.metla.cleaner;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.View;

/** Storage usage ring. */
final class RingView extends View {
    private final Paint track = new Paint(Paint.ANTI_ALIAS_FLAG), arc = new Paint(Paint.ANTI_ALIAS_FLAG),
            text = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF box = new RectF();
    private float frac;

    RingView(Context c) {
        super(c);
        int fg = Ui.attrColor(c, android.R.attr.textColorPrimary);
        float stroke = Ui.dp(c, 14);
        for (Paint p : new Paint[]{track, arc}) {
            p.setStyle(Paint.Style.STROKE);
            p.setStrokeWidth(stroke);
            p.setStrokeCap(Paint.Cap.ROUND);
        }
        track.setColor((fg & 0x00ffffff) | 0x22000000);
        arc.setColor(Ui.attrColor(c, android.R.attr.colorAccent));
        text.setColor(fg);
        text.setTextAlign(Paint.Align.CENTER);
        text.setTextSize(Ui.dp(c, 30));
        text.setTypeface(Typeface.DEFAULT_BOLD);
    }

    void setFraction(float f) {
        frac = Math.max(0, Math.min(1, f));
        invalidate();
    }

    @Override protected void onMeasure(int w, int h) {
        int s = Ui.dp(getContext(), 170);
        setMeasuredDimension(s, s);
    }

    @Override protected void onDraw(Canvas c) {
        float half = track.getStrokeWidth() / 2;
        box.set(half, half, getWidth() - half, getHeight() - half);
        c.drawArc(box, 0, 360, false, track);
        if (frac > 0) c.drawArc(box, -90, 360 * frac, false, arc);
        c.drawText(Math.round(frac * 100) + "%", getWidth() / 2f, getHeight() / 2f - (text.ascent() + text.descent()) / 2, text);
    }
}
