package com.galin.livemic

import android.app.Application
import com.google.android.material.color.DynamicColors

class LiveMicApp : Application() {
    override fun onCreate() {
        super.onCreate()
        // Pixel 上跟随壁纸取色（Material You）
        DynamicColors.applyToActivitiesIfAvailable(this)
    }
}
