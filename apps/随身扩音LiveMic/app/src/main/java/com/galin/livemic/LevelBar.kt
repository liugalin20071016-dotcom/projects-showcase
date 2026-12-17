package com.galin.livemic

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import android.util.AttributeSet
import android.view.View
import kotlin.math.abs

/** 极简电平条：一条轨道 + 一段填充，数值没变就不重绘（比 Material 进度条省很多 GPU）。 */
class LevelBar @JvmOverloads constructor(
    context: Context, attrs: AttributeSet? = null,
) : View(context, attrs) {

    private val trackPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val fillPaint = Paint(Paint.ANTI_ALIAS_FLAG)
    private val rect = RectF()

    /** 0..1 */
    var level = 0f
        set(v) {
            val c = v.coerceIn(0f, 1f)
            if (abs(c - field) < 0.004f) return
            field = c
            invalidate()
        }

    fun setColors(track: Int, fill: Int) {
        trackPaint.color = track
        fillPaint.color = fill
        invalidate()
    }

    override fun onDraw(canvas: Canvas) {
        val h = height.toFloat()
        val r = h / 2
        rect.set(0f, 0f, width.toFloat(), h)
        canvas.drawRoundRect(rect, r, r, trackPaint)
        if (level > 0f) {
            rect.right = (width * level).coerceAtLeast(h)
            canvas.drawRoundRect(rect, r, r, fillPaint)
        }
    }
}
