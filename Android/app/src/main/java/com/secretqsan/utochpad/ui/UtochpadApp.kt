package com.secretqsan.utochpad.ui

import android.app.Activity
import androidx.compose.runtime.Composable
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.view.WindowCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.secretqsan.utochpad.UtochpadController
import com.secretqsan.utochpad.data.AppTheme
import com.secretqsan.utochpad.ui.theme.UtochpadTheme

@Composable
fun UtochpadApp(controller: UtochpadController) {
    val state by controller.state.collectAsStateWithLifecycle()
    val dark = state.theme == AppTheme.Dark

    UtochpadTheme(darkTheme = dark) {
        SoftTheme(darkTheme = dark) {
            SystemBarsAppearance(dark)
            if (!state.paired) {
                PairScreen(controller, state)
            } else {
                MainScreen(controller, state)
            }
        }
    }
}

@Composable
internal fun SystemBarsAppearance(darkTheme: Boolean) {
    val view = LocalView.current
    val activity = LocalContext.current as? Activity ?: return

    SideEffect {
        val controller = WindowCompat.getInsetsController(activity.window, view)
        controller.isAppearanceLightStatusBars = !darkTheme
        controller.isAppearanceLightNavigationBars = !darkTheme
    }
}
