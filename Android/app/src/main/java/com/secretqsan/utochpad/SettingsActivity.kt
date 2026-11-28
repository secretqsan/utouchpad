package com.secretqsan.utochpad

import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.compose.runtime.getValue
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.secretqsan.utochpad.data.AppTheme
import com.secretqsan.utochpad.ui.SettingsScreen
import com.secretqsan.utochpad.ui.SystemBarsAppearance
import com.secretqsan.utochpad.ui.applyUtochpadEdgeToEdge
import com.secretqsan.utochpad.ui.theme.UtochpadTheme

class SettingsActivity : FragmentActivity() {
    private val controller: UtochpadController
        get() = (application as UtochpadApplication).controller

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        applyUtochpadEdgeToEdge(controller.state.value.theme == AppTheme.Dark)

        setContent {
            val state by controller.state.collectAsStateWithLifecycle()
            val darkTheme = state.theme == AppTheme.Dark
            UtochpadTheme(darkTheme = darkTheme) {
                SystemBarsAppearance(darkTheme)
                SettingsScreen(
                    controller = controller,
                    state = state,
                    onBack = { finish() },
                )
            }
        }
    }
}
