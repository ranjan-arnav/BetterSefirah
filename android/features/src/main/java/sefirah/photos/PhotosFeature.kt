package sefirah.photos

import android.content.ContentUris
import android.content.Context
import android.database.ContentObserver
import android.graphics.Bitmap
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import android.util.Base64
import android.util.Log
import android.util.LruCache
import android.util.Size
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withTimeoutOrNull
import sefirah.BoundFeature
import sefirah.common.util.canReadPhotos
import sefirah.common.util.shrinkImage
import sefirah.common.util.shrinkImageForBluetooth
import sefirah.domain.interfaces.DeviceManager
import sefirah.domain.interfaces.NetworkManager
import sefirah.domain.model.DevicePreferences
import sefirah.domain.model.PhotoData
import sefirah.domain.model.PhotoInfo
import sefirah.domain.model.PhotoList
import sefirah.domain.model.PhotoListStatus
import sefirah.domain.model.PhotoRequest
import sefirah.domain.model.PhotoVersion
import sefirah.domain.model.PhotosChanged
import java.io.ByteArrayOutputStream
import java.io.FileInputStream
import java.util.concurrent.ConcurrentHashMap
import javax.inject.Inject
import javax.inject.Singleton

/**
 * Shows the latest photos on the desktop. The list only describes them. The desktop then asks for the pictures it needs,
 * piece by piece, so that they never hold up calls or notifications on a slow connection.
 */
@Singleton
class PhotosFeature @Inject constructor(
    private val context: Context,
    deviceManager: DeviceManager,
    private val networkManager: NetworkManager,
) : BoundFeature(deviceManager) {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    /** The photos each desktop was told about. It can't ask for any others. */
    private val listed = ConcurrentHashMap<String, Map<Long, PhotoInfo>>()

    private val smallVersions = object : LruCache<String, ByteArray>(CACHE_BYTES) {
        override fun sizeOf(key: String, value: ByteArray) = value.size
    }
    private val smallVersionLocks = ConcurrentHashMap<String, Mutex>()

    /** Decoding a photo takes a lot of memory. */
    private val decoding = Semaphore(2)

    private var pendingChange: Job? = null
    private val observer = object : ContentObserver(Handler(Looper.getMainLooper())) {
        override fun onChange(selfChange: Boolean) {
            // Taking one photo changes it several times.
            pendingChange?.cancel()
            pendingChange = scope.launch {
                delay(CHANGE_DELAY_MS)
                activeDeviceIds.filter { listed.containsKey(it) }.forEach { networkManager.sendMessage(it, PhotosChanged) }
            }
        }
    }

    override fun isPrefEnabled(prefs: DevicePreferences) = prefs.photoSync

    override fun hasPermissions(): Boolean = canReadPhotos(context)

    override suspend fun onStart() {
        context.contentResolver.registerContentObserver(COLLECTION, true, observer)
    }

    override suspend fun onStop() {
        context.contentResolver.unregisterContentObserver(observer)
        smallVersions.evictAll()
        smallVersionLocks.clear()
    }

    /** Switched on while the desktop is connected, or back after a route change. */
    override suspend fun onStart(deviceId: String) {
        if (listed.containsKey(deviceId)) networkManager.sendMessage(deviceId, PhotosChanged)
    }

    fun sendList(deviceId: String) {
        scope.launch {
            // A desktop that just connected may ask before this feature has started for it.
            withTimeoutOrNull(START_MS) {
                while (hasPermissions() && deviceId !in activeDeviceIds) delay(100)
            }
            val list = when {
                !hasPermissions() -> PhotoList(status = PhotoListStatus.NoPermission)
                deviceId !in activeDeviceIds -> PhotoList(status = PhotoListStatus.Off)
                else -> try {
                    PhotoList(photos = findRecent())
                } catch (e: Exception) {
                    Log.e(TAG, "Could not list the photos", e)
                    PhotoList()
                }
            }
            listed[deviceId] = list.photos.associateBy { it.id }
            networkManager.sendMessage(deviceId, list)
        }
    }

    fun sendPart(deviceId: String, request: PhotoRequest) {
        scope.launch {
            val photo = listed[deviceId]?.get(request.id)?.takeIf { deviceId in activeDeviceIds }
            val part = try {
                photo?.let { read(it, request, networkManager.isOnBluetooth(deviceId)) }
            } catch (e: Exception) {
                Log.w(TAG, "Could not read photo ${request.id}", e)
                null
            }
            // Without a total, such as for a photo that was deleted, the desktop gives up.
            networkManager.sendMessage(deviceId, part ?: PhotoData(request.id, request.version, request.offset))
        }
    }

    private suspend fun read(photo: PhotoInfo, request: PhotoRequest, isOnBluetooth: Boolean): PhotoData? {
        val length = request.length.coerceIn(1, MAX_PART_BYTES)
        val offset = request.offset.coerceAtLeast(0)
        if (request.version == PhotoVersion.Original) {
            context.contentResolver.openFileDescriptor(uriOf(photo.id), "r")?.use { file ->
                FileInputStream(file.fileDescriptor).use { input ->
                    val total = input.channel.size()
                    if (offset >= total) return null
                    input.channel.position(offset)
                    val buffer = ByteArray(minOf(length.toLong(), total - offset).toInt())
                    var count = 0
                    while (count < buffer.size) {
                        val read = input.read(buffer, count, buffer.size - count)
                        if (read < 0) return null
                        count += read
                    }
                    return PhotoData(photo.id, request.version, offset, total, Base64.encodeToString(buffer, Base64.NO_WRAP))
                }
            }
            return null
        }

        val image = smallVersion(photo, request.version, isOnBluetooth) ?: return null
        if (offset >= image.size) return null
        val count = minOf(length.toLong(), image.size - offset).toInt()
        return PhotoData(photo.id, request.version, offset, image.size.toLong(), Base64.encodeToString(image, offset.toInt(), count, Base64.NO_WRAP))
    }

    private suspend fun smallVersion(photo: PhotoInfo, version: PhotoVersion, isOnBluetooth: Boolean): ByteArray? {
        // The same for every connection, as it may change between two parts of a picture.
        val key = "${photo.id}_${photo.modified}_$version"
        // The desktop asks for several parts at once. Only the first request should make the picture.
        return smallVersionLocks.getOrPut(key) { Mutex() }.withLock {
            smallVersions.get(key) ?: decoding.withPermit {
                when {
                    version == PhotoVersion.Thumbnail -> thumbnail(photo.id)
                    isOnBluetooth -> readAll(photo.id)?.let(::shrinkImageForBluetooth)
                    else -> shrink(photo.id, PREVIEW_SIZE)
                }
            }?.also { smallVersions.put(key, it) }
        }
    }

    private fun thumbnail(id: Long): ByteArray? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return shrink(id, THUMBNAIL_SIZE)

        val bitmap = context.contentResolver.loadThumbnail(uriOf(id), Size(THUMBNAIL_SIZE, THUMBNAIL_SIZE), null)
        return ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.JPEG, 75, it) }.toByteArray()
    }

    private fun shrink(id: Long, size: Int): ByteArray? =
        readAll(id)?.let { shrinkImage(it, size) }

    private fun readAll(id: Long): ByteArray? = context.contentResolver.openInputStream(uriOf(id))?.use { it.readBytes() }

    /** Photos and screenshots the user took, but not what apps like WhatsApp save. */
    private fun findRecent(): List<PhotoInfo> {
        val pathColumn = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) MediaStore.Images.Media.RELATIVE_PATH
        else @Suppress("DEPRECATION") MediaStore.Images.Media.DATA
        val columns = arrayOf(
            MediaStore.Images.Media._ID, MediaStore.Images.Media.DISPLAY_NAME, MediaStore.Images.Media.MIME_TYPE,
            MediaStore.Images.Media.DATE_ADDED, MediaStore.Images.Media.DATE_MODIFIED, MediaStore.Images.Media.SIZE
        )
        val photos = mutableListOf<PhotoInfo>()
        context.contentResolver.query(
            COLLECTION, columns, "$pathColumn LIKE ? OR $pathColumn LIKE ?", arrayOf("%DCIM/%", "%Screenshots/%"),
            "${MediaStore.Images.Media.DATE_ADDED} DESC, ${MediaStore.Images.Media._ID} DESC"
        )?.use { cursor ->
            while (cursor.moveToNext() && photos.size < MAX_PHOTOS) {
                // Still being written.
                if (cursor.getLong(5) <= 0) continue
                photos += PhotoInfo(
                    id = cursor.getLong(0),
                    name = cursor.getString(1) ?: "${cursor.getLong(0)}.jpg",
                    mimeType = cursor.getString(2) ?: "image/jpeg",
                    added = cursor.getLong(3),
                    modified = cursor.getLong(4),
                    size = cursor.getLong(5)
                )
            }
        }
        return photos
    }

    private companion object {
        const val TAG = "PhotosFeature"
        const val MAX_PHOTOS = 20
        const val THUMBNAIL_SIZE = 320
        const val PREVIEW_SIZE = 2048
        const val MAX_PART_BYTES = 1024 * 1024
        const val CACHE_BYTES = 8 * 1024 * 1024
        const val CHANGE_DELAY_MS = 2_000L
        const val START_MS = 2_000L
        val COLLECTION: Uri = MediaStore.Images.Media.EXTERNAL_CONTENT_URI

        fun uriOf(id: Long): Uri = ContentUris.withAppendedId(COLLECTION, id)
    }
}
