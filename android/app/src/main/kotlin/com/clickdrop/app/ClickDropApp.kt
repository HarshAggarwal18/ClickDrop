package com.clickdrop.app

import android.app.Application
import android.content.Context

class ClickDropApp : Application() {
    val engine: Engine by lazy { Engine(this) }

    override fun onCreate() {
        super.onCreate()
        Notifications.createChannels(this)
    }
}

val Context.engine: Engine get() = (applicationContext as ClickDropApp).engine
