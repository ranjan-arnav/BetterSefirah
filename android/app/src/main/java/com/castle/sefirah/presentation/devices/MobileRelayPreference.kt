package com.castle.sefirah.presentation.devices

import android.content.Intent
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.res.vectorResource
import androidx.compose.ui.text.input.PasswordVisualTransformation
import com.castle.sefirah.presentation.settings.components.TextPreferenceWidget
import sefirah.common.R
import sefirah.common.util.NEARBY_DEVICES_PERMISSIONS
import sefirah.network.BluetoothLink
import sefirah.network.RelaySettings

/** Says whether the Bluetooth link can be used, and asks for the permission it needs. */
@Composable
internal fun BluetoothLinkPreference() {
    val context = LocalContext.current
    var permitted by remember { mutableStateOf(BluetoothLink.isPermitted(context)) }
    val requester = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
        permitted = BluetoothLink.isPermitted(context)
    }

    TextPreferenceWidget(
        title = stringResource(R.string.bluetooth_link_title),
        subtitle = stringResource(if (permitted) R.string.bluetooth_link_summary else R.string.bluetooth_link_permission),
        icon = ImageVector.vectorResource(R.drawable.ic_bluetooth),
        onPreferenceClick = {
            if (permitted) context.startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS))
            else requester.launch(NEARBY_DEVICES_PERMISSIONS)
        }
    )
}

@Composable
internal fun MobileRelayPreference(deviceId: String) {
    val context = LocalContext.current
    var enabled by remember(deviceId) { mutableStateOf(RelaySettings.isEnabled(context, deviceId)) }
    var editing by remember(deviceId) { mutableStateOf(false) }

    TextPreferenceWidget(
        title = stringResource(R.string.mobile_relay_title),
        subtitle = stringResource(if (enabled) R.string.mobile_relay_configured else R.string.mobile_relay_summary),
        icon = ImageVector.vectorResource(R.drawable.ic_wifi),
        onPreferenceClick = { editing = true }
    )

    if (editing) {
        var code by remember(deviceId) { mutableStateOf("") }
        var invalid by remember(deviceId) { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { editing = false },
            title = { Text(stringResource(R.string.mobile_relay_title)) },
            text = {
                Column {
                    Text(stringResource(R.string.mobile_relay_instructions))
                    OutlinedTextField(
                        value = code,
                        onValueChange = {
                            code = it
                            invalid = false
                        },
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text(stringResource(R.string.mobile_relay_code)) },
                        supportingText = { if (invalid) Text(stringResource(R.string.mobile_relay_invalid_code)) },
                        visualTransformation = PasswordVisualTransformation(),
                        singleLine = true,
                        isError = invalid
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    if (RelaySettings.isValid(code)) {
                        RelaySettings.save(context, deviceId, code)
                        enabled = true
                        editing = false
                    } else {
                        invalid = true
                    }
                }) { Text(stringResource(R.string.mobile_relay_save)) }
            },
            dismissButton = {
                if (enabled) {
                    TextButton(onClick = {
                        RelaySettings.save(context, deviceId, "")
                        enabled = false
                        editing = false
                    }) { Text(stringResource(R.string.mobile_relay_disable)) }
                } else {
                    TextButton(onClick = { editing = false }) { Text(stringResource(android.R.string.cancel)) }
                }
            }
        )
    }
}
