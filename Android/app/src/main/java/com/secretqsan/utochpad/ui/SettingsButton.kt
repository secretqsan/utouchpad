package com.secretqsan.utochpad.ui

import android.content.Intent
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.secretqsan.utochpad.R
import com.secretqsan.utochpad.SettingsActivity
import top.yukonga.miuix.kmp.basic.Icon
import top.yukonga.miuix.kmp.basic.IconButton
import top.yukonga.miuix.kmp.icon.MiuixIcons
import top.yukonga.miuix.kmp.icon.extended.Settings

@Composable
internal fun SettingsIconButton(modifier: Modifier = Modifier) {
    val context = LocalContext.current

    IconButton(
        onClick = {
            context.startActivity(Intent(context, SettingsActivity::class.java))
        },
        modifier = modifier,
    ) {
        Icon(
            imageVector = MiuixIcons.Settings,
            contentDescription = stringResource(R.string.settings_title),
            tint = LocalSoft.current.inkStrong,
            modifier = Modifier.size(22.dp),
        )
    }
}
