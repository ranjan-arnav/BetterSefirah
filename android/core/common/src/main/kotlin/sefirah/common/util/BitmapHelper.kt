package sefirah.common.util

import java.nio.ByteBuffer
import kotlin.math.sqrt
import android.os.Build
import android.graphics.ImageDecoder
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.drawable.BitmapDrawable
import android.graphics.drawable.Drawable
import android.util.Base64
import android.util.Log
import androidx.core.graphics.createBitmap
import androidx.core.graphics.drawable.IconCompat
import androidx.core.graphics.scale
import java.io.ByteArrayOutputStream


fun bitmapToBase64(bitmap: Bitmap): String {
    val outputStream = ByteArrayOutputStream()
    bitmap.compress(Bitmap.CompressFormat.PNG, 100, outputStream)
    val byteArray = outputStream.toByteArray()
    return Base64.encodeToString(byteArray, Base64.NO_WRAP)
}

/** A small JPEG of [base64], for sending over mobile data. Null if it isn't an image. */
fun shrinkBase64Image(base64: String, maxSize: Int = 320): String? {
    val bitmap = base64ToBitmap(base64) ?: return null
    val scale = minOf(1f, maxSize.toFloat() / maxOf(bitmap.width, bitmap.height))
    val small = Bitmap.createScaledBitmap(
        bitmap, (bitmap.width * scale).toInt().coerceAtLeast(1), (bitmap.height * scale).toInt().coerceAtLeast(1), true
    )
    val outputStream = ByteArrayOutputStream()
    small.compress(Bitmap.CompressFormat.JPEG, 80, outputStream)
    return Base64.encodeToString(outputStream.toByteArray(), Base64.NO_WRAP)
}

/** About three seconds over Bluetooth, which manages 60 to 100 KB per second next to Wi-Fi and headphones. */
const val BLUETOOTH_IMAGE_BYTES = 220 * 1024

/** A JPEG small enough for Bluetooth. Text stays readable, and only pictures full of detail lose more than a little. */
fun shrinkImageForBluetooth(image: ByteArray): ByteArray? =
    shrinkImage(image, maxPixels = 2_000_000, quality = 75)?.takeIf { it.size <= BLUETOOTH_IMAGE_BYTES }
        ?: shrinkImage(image, maxPixels = 2_000_000, quality = 55)?.takeIf { it.size <= BLUETOOTH_IMAGE_BYTES }
        ?: shrinkImage(image, maxPixels = 1_200_000, quality = 55)

/**
 * A JPEG of [image] that is at most [maxSize] pixels wide and high, and [maxPixels] in total, the right way up.
 * Null if it isn't an image.
 */
fun shrinkImage(image: ByteArray, maxSize: Int = Int.MAX_VALUE, maxPixels: Int = Int.MAX_VALUE, quality: Int = 85): ByteArray? = try {
    val bitmap = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
        ImageDecoder.decodeBitmap(ImageDecoder.createSource(ByteBuffer.wrap(image))) { decoder, info, _ ->
            val scale = minOf(
                1f, maxSize.toFloat() / maxOf(info.size.width, info.size.height),
                sqrt(maxPixels.toFloat() / (info.size.width.toFloat() * info.size.height))
            )
            decoder.setTargetSize(
                (info.size.width * scale).toInt().coerceAtLeast(1), (info.size.height * scale).toInt().coerceAtLeast(1)
            )
            decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
        }
    } else {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(image, 0, image.size, bounds)
        val options = BitmapFactory.Options().apply {
            inSampleSize = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / inSampleSize > maxSize ||
                bounds.outWidth.toLong() * bounds.outHeight / (inSampleSize * inSampleSize) > maxPixels
            ) inSampleSize *= 2
        }
        BitmapFactory.decodeByteArray(image, 0, image.size, options)
    }
    ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.JPEG, quality, it) }.toByteArray()
} catch (e: Exception) {
    Log.e("BitmapHelper", "Error shrinking image", e)
    null
}

private fun scaleDown(bitmap: Bitmap, maxSize: Int): Bitmap {
    val largest = maxOf(bitmap.width, bitmap.height)
    if (largest <= maxSize) return bitmap

    // Those in graphics memory can't be drawn from.
    val source = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && bitmap.config == Bitmap.Config.HARDWARE) {
        bitmap.copy(Bitmap.Config.ARGB_8888, false) ?: return bitmap
    } else {
        bitmap
    }
    val scale = maxSize.toFloat() / largest
    return source.scale((source.width * scale).toInt().coerceAtLeast(1), (source.height * scale).toInt().coerceAtLeast(1))
}

/** Album art, which is many times smaller as a JPEG. */
fun bitmapToSmallBase64(bitmap: Bitmap, maxSize: Int): String {
    val outputStream = ByteArrayOutputStream()
    scaleDown(bitmap, maxSize).compress(Bitmap.CompressFormat.JPEG, 80, outputStream)
    return Base64.encodeToString(outputStream.toByteArray(), Base64.NO_WRAP)
}

fun drawableToBitmap(drawable: Drawable): Bitmap {
    if (drawable is BitmapDrawable) {
        return drawable.bitmap
    }
    val bitmap = createBitmap(drawable.intrinsicWidth, drawable.intrinsicHeight)
    val canvas = Canvas(bitmap)
    drawable.setBounds(0, 0, canvas.width, canvas.height)
    drawable.draw(canvas)
    return bitmap
}

fun drawableToBase64(drawable: Drawable, maxSize: Int = Int.MAX_VALUE): String? {
    val bitmap = scaleDown(drawableToBitmap(drawable), maxSize)
    val outputStream = ByteArrayOutputStream()
    bitmap.compress(Bitmap.CompressFormat.PNG, 100, outputStream)
    val byteArray = outputStream.toByteArray()
    return Base64.encodeToString(byteArray, Base64.NO_WRAP)
}

fun base64ToBitmap(base64String: String?): Bitmap? {
    return try {
        if (base64String == null) return null
        val decodedBytes = Base64.decode(base64String, Base64.NO_WRAP)
        BitmapFactory.decodeByteArray(decodedBytes, 0, decodedBytes.size)
    } catch (e: Exception) {
        Log.e("BitmapHelper", "Error decoding base64 thumbnail", e)
        null
    }
}

fun base64ToIconCompat(base64String: String?): IconCompat? {
    val bitmap = base64ToBitmap(base64String)
    return if (bitmap != null) {
        IconCompat.createWithBitmap(bitmap)
    }
    else {
        null
    }
}

fun drawableToBase64Compressed(
    drawable: Drawable, 
    maxSize: Int = 1024
): String? {
    if (drawable !is BitmapDrawable) return null
    
    val originalBitmap = drawable.bitmap
    val originalSize = originalBitmap.byteCount
    
    // Calculate dynamic quality based on original image size
    // For images > 8MB, use minimum quality (30)
    // For images < 1MB, use maximum quality (90)
    // For images in between, scale quality linearly
    val quality = when {
        originalSize >= 8_000_000 -> 30  // Minimum quality for very large images
        originalSize <= 1_000_000 -> 90  // Maximum quality for small images
        else -> {
            // Linear interpolation between 90 and 30 based on size
            val sizeRatio = (originalSize - 1_000_000) / 7_000_000f
            (90 - (sizeRatio * 60)).toInt()  // 60 is the range between max (90) and min (30)
        }
    }
    
    // Calculate scaling factor to reduce size while maintaining aspect ratio
    val scale = maxSize.toFloat() / maxOf(originalBitmap.width, originalBitmap.height)
    val targetWidth = (originalBitmap.width * scale).toInt()
    val targetHeight = (originalBitmap.height * scale).toInt()
    
    // Create scaled bitmap
    val scaledBitmap = originalBitmap.scale(targetWidth, targetHeight)
    
    // Compress to bytes
    val outputStream = ByteArrayOutputStream()
    scaledBitmap.compress(
        Bitmap.CompressFormat.PNG,
        quality.coerceIn(30, 90),  // Ensure quality stays within reasonable bounds
        outputStream
    )
    
    // Convert to Base64
    val byteArray = outputStream.toByteArray()
    return Base64.encodeToString(byteArray, Base64.NO_WRAP)
}