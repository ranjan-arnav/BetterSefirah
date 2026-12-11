package sefirah.common.util

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.PowerManager
import android.provider.Settings
import androidx.core.content.getSystemService

data class PermissionStates(
    val notificationGranted: Boolean = false,
    val batteryGranted: Boolean = false,
    val locationGranted: Boolean = false,
    val nearbyDevicesGranted: Boolean = false,
    val overlayGranted: Boolean = false,
    val storageGranted: Boolean = false,
    val accessibilityGranted: Boolean = false,
    val shizukuGranted: Boolean = false,
    val notificationListenerGranted: Boolean = false,
    val readSensitiveNotificationsGranted: Boolean = false,
    val smsPermissionGranted: Boolean = false,
    val contactsGranted: Boolean = false,
    val phoneStateGranted: Boolean = false,
    val callLogsGranted: Boolean = false,
    val missingCallNotifierPermissions: List<String> = emptyList(),
    val photosGranted: Boolean = false,
)

fun checkNotificationPermission(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
        val granted = context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) ==
                PackageManager.PERMISSION_GRANTED
        if (granted) {
            onGranted(Manifest.permission.POST_NOTIFICATIONS)
        }
        granted
    } else {
        true
    }
}

fun checkBatteryOptimization(context: Context): Boolean {
    return context.getSystemService<PowerManager>()?.isIgnoringBatteryOptimizations(context.packageName)
        ?: false
}

fun checkLocationPermissions(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    val hasFineLocation = context.checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION) ==
            PackageManager.PERMISSION_GRANTED
    val hasBackgroundLocation = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
        context.checkSelfPermission(Manifest.permission.ACCESS_BACKGROUND_LOCATION) ==
                PackageManager.PERMISSION_GRANTED
    } else {
        true // Background location permission not required for Android 9 and below
    }
    
    if (hasFineLocation) {
        onGranted(Manifest.permission.ACCESS_FINE_LOCATION)
        onGranted(Manifest.permission.ACCESS_COARSE_LOCATION)
    }
    if (hasBackgroundLocation && Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
        onGranted(Manifest.permission.ACCESS_BACKGROUND_LOCATION)
    }
    
    return hasFineLocation && hasBackgroundLocation
}

@SuppressLint("InlinedApi")
val NEARBY_DEVICES_PERMISSIONS = arrayOf(
    Manifest.permission.BLUETOOTH_CONNECT,
    Manifest.permission.BLUETOOTH_SCAN,
)

fun nearbyDevicesPermissionGranted(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return true

    val allGranted = NEARBY_DEVICES_PERMISSIONS.all {
        context.checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED
    }
    if (allGranted) NEARBY_DEVICES_PERMISSIONS.forEach { onGranted(it) }
    return allGranted
}

fun checkStoragePermission(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        Environment.isExternalStorageManager()
    } else {
        val granted = context.checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) ==
                PackageManager.PERMISSION_GRANTED
        if (granted) {
            onGranted(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        }
        granted
    }
}

/** What to ask for to show photos on the desktop. */
fun photoPermissions(): Array<String> = when {
    Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE ->
        arrayOf(Manifest.permission.READ_MEDIA_IMAGES, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED)
    Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU -> arrayOf(Manifest.permission.READ_MEDIA_IMAGES)
    else -> arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)
}

/** One is enough. On Android 14 and later, the user may allow only some photos. */
fun canReadPhotos(context: Context): Boolean = checkStoragePermission(context) ||
    photoPermissions().any { context.checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }

fun openAppSettings(context: Context) {
    val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
        data = Uri.fromParts("package", context.packageName, null)
        addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
    }
    context.startActivity(intent)
}

fun isAccessibilityServiceEnabled(context: Context, accessibilityServiceName: String?): Boolean {
    val enabledServices = Settings.Secure.getString(
        context.contentResolver,
        Settings.Secure.ENABLED_ACCESSIBILITY_SERVICES
    )
    return accessibilityServiceName?.let { enabledServices?.contains(it) } == true
}

fun isNotificationListenerEnabled(context: Context): Boolean {
    val flat = Settings.Secure.getString(
        context.contentResolver,
        "enabled_notification_listeners"
    )
    return flat?.contains(context.packageName) == true
}

fun smsPermissionGranted(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    val readSmsPermission = context.checkSelfPermission(Manifest.permission.READ_SMS) ==
        PackageManager.PERMISSION_GRANTED
    val sendSmsPermission = context.checkSelfPermission(Manifest.permission.SEND_SMS) ==
        PackageManager.PERMISSION_GRANTED

    val allGranted = readSmsPermission && sendSmsPermission

    if (allGranted) {
        onGranted(Manifest.permission.READ_SMS)
        onGranted(Manifest.permission.SEND_SMS)
    }

    return allGranted
}

fun isContactsPermissionGranted(context: Context) : Boolean {
    return context.checkSelfPermission(Manifest.permission.READ_CONTACTS) == PackageManager.PERMISSION_GRANTED
}

fun contactsPermissionGranted(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    val granted = context.checkSelfPermission(Manifest.permission.READ_CONTACTS) ==
        PackageManager.PERMISSION_GRANTED
    if (granted) {
        onGranted(Manifest.permission.READ_CONTACTS)
    }
    return granted
}

fun phoneStatePermissionGranted(
    context: Context,
    onGranted: (String) -> Unit = {}
): Boolean {
    val phoneStateGranted = context.checkSelfPermission(Manifest.permission.READ_PHONE_STATE) ==
        PackageManager.PERMISSION_GRANTED
    if (phoneStateGranted) {
        onGranted(Manifest.permission.READ_PHONE_STATE)
    }
    return phoneStateGranted
}


/** Reading call state, seeing who is calling, and answering, declining or making calls from the desktop. */
fun callNotifierPermissions(): List<String> = buildList {
    add(Manifest.permission.READ_PHONE_STATE)
    add(Manifest.permission.READ_CALL_LOG)
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) add(Manifest.permission.ANSWER_PHONE_CALLS)
    add(Manifest.permission.CALL_PHONE)
}

fun missingCallNotifierPermissions(context: Context): List<String> =
    callNotifierPermissions().filter { context.checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }

fun canMakeCalls(context: Context): Boolean =
    context.checkSelfPermission(Manifest.permission.CALL_PHONE) == PackageManager.PERMISSION_GRANTED

fun canControlCalls(context: Context): Boolean = Build.VERSION.SDK_INT >= Build.VERSION_CODES.P &&
    context.checkSelfPermission(Manifest.permission.ANSWER_PHONE_CALLS) == PackageManager.PERMISSION_GRANTED

fun isCallLogsPermissionGranted(context: Context) : Boolean {
    return context.checkSelfPermission(Manifest.permission.READ_CALL_LOG) == PackageManager.PERMISSION_GRANTED
}