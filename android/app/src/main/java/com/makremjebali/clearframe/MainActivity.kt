package com.makremjebali.clearframe

import android.app.Activity
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.Gravity
import android.view.TextureView
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.TextView
import androidx.media3.common.MediaItem
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.PlayerView
import ai.onnxruntime.OnnxTensor
import ai.onnxruntime.OrtEnvironment
import ai.onnxruntime.OrtSession
import org.json.JSONObject
import java.io.File
import java.nio.FloatBuffer
import java.util.concurrent.Executors
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sqrt

/**
 * ClearFrame for Android phone, Android Box and Android TV.
 * Product rule: hide ONLY nudity, sex and kissing; keep everything else.
 * All analysis local. Realtime blur/hide + skip (stream-safe); local-file
 * scan-ahead frontier is the next phase, same as desktop.
 */
class MainActivity : Activity() {
    private lateinit var player: ExoPlayer
    private lateinit var playerView: PlayerView
    private lateinit var badge: TextView
    private lateinit var hideOverlay: TextView
    private val handler = Handler(Looper.getMainLooper())
    private val inferPool = Executors.newSingleThreadExecutor()
    private val kissPool = Executors.newSingleThreadExecutor()
    @Volatile private var inferBusy = false
    @Volatile private var kissBusy = false
    @Volatile private var lastKiss = -1.0
    @Volatile private var lastKissTimeMs = -1L
    @Volatile private var modelsReady = false
    @Volatile private var modelError: String? = null
    private var env: OrtEnvironment? = null
    private var explicitSession: OrtSession? = null
    private var kissSession: OrtSession? = null
    private var kissPositive: List<FloatArray> = emptyList()
    private var kissNegative: List<FloatArray> = emptyList()
    private var hits = 0
    private var cleanHits = 0
    private var blurHoldUntil = 0L
    private var skipUntil = 0L
    private var actedKissTimeMs = -1L
    private var wasMuted = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = FrameLayout(this).apply { setBackgroundColor(Color.rgb(10, 12, 20)) }

        player = ExoPlayer.Builder(this).build()
        playerView = layoutInflater.inflate(R.layout.player, root, false) as PlayerView
        playerView.player = player
        playerView.setShowBuffering(PlayerView.SHOW_BUFFERING_WHEN_PLAYING)
        root.addView(playerView, FrameLayout.LayoutParams(-1, -1))

        hideOverlay = TextView(this).apply {
            text = "ClearFrame — scene hidden"
            setTextColor(Color.rgb(255, 176, 32)); textSize = 22f; gravity = Gravity.CENTER
            setBackgroundColor(Color.BLACK); visibility = View.GONE
        }
        root.addView(hideOverlay, FrameLayout.LayoutParams(-1, -1))

        badge = TextView(this).apply {
            text = "ClearFrame: loading models…"
            setTextColor(Color.rgb(255, 176, 32)); textSize = 13f
            setBackgroundColor(Color.argb(235, 10, 12, 20)); setPadding(18, 10, 18, 10)
        }
        root.addView(badge, FrameLayout.LayoutParams(-2, -2, Gravity.BOTTOM or Gravity.START).apply {
            leftMargin = 16; bottomMargin = 16
        })

        val bar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL; setBackgroundColor(Color.argb(220, 10, 12, 20))
            setPadding(12, 8, 12, 8)
        }
        val openBtn = Button(this).apply {
            text = "Open video file"; isFocusable = true
            setOnClickListener {
                startActivityForResult(Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
                    addCategory(Intent.CATEGORY_OPENABLE); type = "video/*"
                }, 42)
            }
        }
        val urlBox = EditText(this).apply {
            hint = "Stream URL (https://… .mp4/.m3u8)"; setTextColor(Color.WHITE)
            setHintTextColor(Color.GRAY); isFocusable = true
        }
        val playUrlBtn = Button(this).apply {
            text = "Play URL"; isFocusable = true
            setOnClickListener {
                val u = urlBox.text.toString().trim()
                if (u.isNotEmpty()) play(Uri.parse(u))
            }
        }
        bar.addView(openBtn)
        bar.addView(urlBox, LinearLayout.LayoutParams(0, -2, 1f))
        bar.addView(playUrlBtn)
        root.addView(bar, FrameLayout.LayoutParams(-1, -2, Gravity.TOP))
        setContentView(root)
        openBtn.requestFocus()

        inferPool.execute { loadModels() }
        handler.post(tick)
    }

    private fun assetFile(name: String): File {
        val f = File(filesDir, name)
        if (!f.exists() || f.length() == 0L) {
            assets.open("models/$name").use { input -> f.outputStream().use { input.copyTo(it) } }
        }
        return f
    }

    private fun loadModels() {
        try {
            env = OrtEnvironment.getEnvironment()
            val opts = OrtSession.SessionOptions().apply {
                setIntraOpNumThreads(max(2, Runtime.getRuntime().availableProcessors() / 2))
                try { addNnapi() } catch (_: Exception) { /* CPU fallback */ }
            }
            explicitSession = env!!.createSession(assetFile("notsosafety-nano.onnx").absolutePath, opts)
            kissSession = env!!.createSession(assetFile("siglip2-vision-q4.onnx").absolutePath, opts)
            val prompts = JSONObject(assets.open("models/kissing-prompts.json").bufferedReader().readText())
            fun parse(key: String): List<FloatArray> {
                val arr = prompts.getJSONArray(key); val out = mutableListOf<FloatArray>()
                for (i in 0 until arr.length()) {
                    val row = arr.getJSONArray(i)
                    out.add(FloatArray(row.length()) { row.getDouble(it).toFloat() })
                }
                return out
            }
            kissPositive = parse("positive"); kissNegative = parse("negative")
            modelsReady = true
            runOnUiThread { badge.text = "ClearFrame: ON — open a video file or play a stream URL" }
        } catch (e: Exception) {
            modelError = e.message
            runOnUiThread { badge.text = "ClearFrame: OFF — model failed to load (${e.message})" }
        }
    }

    private fun play(uri: Uri) {
        player.setMediaItem(MediaItem.fromUri(uri))
        player.prepare(); player.play()
        badge.text = "ClearFrame: ON — filtering (nudity, sex, kissing)"
    }

    @Deprecated("activity result")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == 42 && resultCode == RESULT_OK) data?.data?.let { play(it) }
    }

    private fun textureView(): TextureView? {
        fun find(v: View): TextureView? {
            if (v is TextureView) return v
            if (v is ViewGroup) for (i in 0 until v.childCount) find(v.getChildAt(i))?.let { return it }
            return null
        }
        return find(playerView)
    }

    /** Two undistorted 256x256 views: centre crop + letterbox pad. */
    private fun views(frame: Bitmap): Pair<Bitmap, Bitmap> {
        val side = min(frame.width, frame.height)
        val center = Bitmap.createBitmap(frame, (frame.width - side) / 2, (frame.height - side) / 2, side, side)
        val centerScaled = Bitmap.createScaledBitmap(center, 256, 256, true)
        val pad = Bitmap.createBitmap(256, 256, Bitmap.Config.ARGB_8888)
        val c = Canvas(pad); c.drawColor(Color.BLACK)
        val scale = min(256f / frame.width, 256f / frame.height)
        val w = (frame.width * scale).toInt(); val h = (frame.height * scale).toInt()
        c.drawBitmap(frame, null, Rect((256 - w) / 2, (256 - h) / 2, (256 + w) / 2, (256 + h) / 2), Paint(Paint.FILTER_BITMAP_FLAG))
        return centerScaled to pad
    }

    private fun inputOf(bmp: Bitmap): FloatArray {
        val px = IntArray(256 * 256); bmp.getPixels(px, 0, 256, 0, 0, 256, 256)
        val n = 256 * 256; val input = FloatArray(3 * n)
        for (i in 0 until n) {
            input[i] = Color.red(px[i]) / 127.5f - 1f
            input[n + i] = Color.green(px[i]) / 127.5f - 1f
            input[2 * n + i] = Color.blue(px[i]) / 127.5f - 1f
        }
        return input
    }

    private fun explicitScores(input: FloatArray): FloatArray {
        val tensor = OnnxTensor.createTensor(env, FloatBuffer.wrap(input), longArrayOf(1, 3, 256, 256))
        val out = explicitSession!!.run(mapOf(explicitSession!!.inputNames.first() to tensor))
        @Suppress("UNCHECKED_CAST")
        val scores = (out[0].value as Array<FloatArray>)[0]
        tensor.close(); out.close()
        return scores
    }

    private fun startKiss(input: FloatArray, frameTimeMs: Long) {
        if (kissBusy || kissSession == null) return
        kissBusy = true
        kissPool.execute {
            try {
                val tensor = OnnxTensor.createTensor(env, FloatBuffer.wrap(input), longArrayOf(1, 3, 256, 256))
                val out = kissSession!!.run(mapOf("pixel_values" to tensor))
                @Suppress("UNCHECKED_CAST")
                val pooled = (out["pooler_output"].get().value as Array<FloatArray>)[0]
                var norm = 0.0; for (v in pooled) norm += v * v; norm = sqrt(norm)
                if (norm > 0) {
                    fun cos(p: FloatArray): Double {
                        var d = 0.0; for (i in pooled.indices) d += pooled[i] / norm * p[i]; return d
                    }
                    val pos = kissPositive.maxOf { cos(it) }
                    val neg = kissNegative.maxOf { cos(it) }
                    lastKiss = if (pos >= 0.04) pos - neg else -1.0
                    lastKissTimeMs = frameTimeMs
                }
                tensor.close(); out.close()
            } catch (_: Exception) { /* badge keeps last score; explicit path unaffected */ }
            kissBusy = false
        }
    }

    private fun hide() {
        if (hideOverlay.visibility != View.VISIBLE) {
            wasMuted = player.volume == 0f
            hideOverlay.visibility = View.VISIBLE
        }
        player.volume = 0f
    }

    private fun restore() {
        hideOverlay.visibility = View.GONE
        if (!wasMuted) player.volume = 1f
    }

    private fun act(reason: String, anchorMs: Long?) {
        hide(); cleanHits = 0
        val dur = player.duration; val now = player.currentPosition
        if (dur > 0) {
            val wanted = if (anchorMs != null) max(now + 2000, anchorMs + 10000) else now + 30000
            val target = min(dur, wanted)
            if (target > now + 1000) player.seekTo(target)
        }
        skipUntil = System.currentTimeMillis() + 900
        blurHoldUntil = System.currentTimeMillis() + 2500
        badge.text = "ClearFrame: skipped $reason scene"
    }

    private val tick = object : Runnable {
        override fun run() {
            handler.postDelayed(this, 200)
            if (!modelsReady || inferBusy || !player.isPlaying) return
            if (System.currentTimeMillis() < skipUntil) return
            val tv = textureView() ?: return
            val frame = try { tv.getBitmap(640, 360) } catch (_: Exception) { null } ?: return
            val frameTimeMs = player.currentPosition
            inferBusy = true
            inferPool.execute {
                try {
                    val (center, pad) = views(frame)
                    val centerInput = inputOf(center)
                    startKiss(centerInput, frameTimeMs)
                    val a = explicitScores(centerInput)
                    val b = explicitScores(inputOf(pad))
                    val explicit = max(a[0], b[0]).toDouble()
                    runOnUiThread { decide(explicit, frameTimeMs) }
                } catch (_: Exception) { /* next tick retries */ }
                inferBusy = false
            }
        }
    }

    private fun decide(explicit: Double, frameTimeMs: Long) {
        val nowPos = player.currentPosition
        val kissFresh = lastKissTimeMs >= 0 && nowPos >= lastKissTimeMs - 1000 && nowPos <= lastKissTimeMs + 12000
        val kissBad = kissFresh && lastKiss >= 0.015 && actedKissTimeMs != lastKissTimeMs
        val kissSuspicious = kissFresh && lastKiss >= 0.005
        val explicitBad = explicit >= 0.15
        val strong = explicit >= 0.20 || kissBad
        val bad = explicitBad || kissBad || kissSuspicious
        if (bad) hide()
        hits = if (explicitBad || kissBad) hits + 1 else 0
        if (bad) cleanHits = 0
        when {
            (explicitBad || kissBad) && (strong || hits >= 2) -> {
                hits = 0
                if (kissBad) actedKissTimeMs = lastKissTimeMs
                act(if (kissBad) "kissing" else "explicit", if (kissBad) lastKissTimeMs else null)
            }
            !bad -> {
                cleanHits++
                if (cleanHits >= 3 && System.currentTimeMillis() >= blurHoldUntil) restore()
                val kissLabel = when {
                    lastKissTimeMs < 0 -> "kiss loading…"
                    !kissFresh -> "kiss checking…"
                    lastKiss <= -0.5 -> "kiss clean"
                    else -> "kiss %.3f".format(lastKiss)
                }
                badge.text = "ClearFrame: ON — filtering (explicit %.2f, %s)".format(explicit, kissLabel)
            }
            else -> badge.text = "ClearFrame: ON — scene hidden, verifying…"
        }
    }

    override fun onPause() { super.onPause(); player.pause() }
    override fun onDestroy() {
        handler.removeCallbacks(tick)
        player.release()
        inferPool.shutdownNow(); kissPool.shutdownNow()
        explicitSession?.close(); kissSession?.close(); env?.close()
        super.onDestroy()
    }
}
