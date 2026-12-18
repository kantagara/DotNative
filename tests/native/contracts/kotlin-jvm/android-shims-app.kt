package android.app

import android.content.Intent

open class Activity {
    open fun startActivityForResult(intent: Intent, code: Int) {}

    open fun finishActivity(code: Int) {}
}
