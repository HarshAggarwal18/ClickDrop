package com.clickdrop.app.ui

import android.provider.Settings
import androidx.annotation.DrawableRes
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.clickdrop.app.R
import com.clickdrop.core.FileCategory
import com.clickdrop.core.FileTypes

// ───────────── Zippy ─────────────

/** Zippy's poses. Each belongs to a moment; never to a list row, a button or a tab. */
enum class Mood(@DrawableRes val res: Int) {
    HERO(R.drawable.zippy_hero),
    WAVE(R.drawable.zippy_wave),
    SCAN(R.drawable.zippy_scan),
    PAIRED(R.drawable.zippy_paired),
    FLY(R.drawable.zippy_fly),
    SEARCH(R.drawable.zippy_search),
    SLEEP(R.drawable.zippy_sleep),
    OFFLINE(R.drawable.zippy_offline),
    GUARD(R.drawable.zippy_guard),
    REVIEW(R.drawable.zippy_review),
    EMPTY(R.drawable.zippy_empty),
}

@Composable
private fun animationsOn(): Boolean {
    val context = LocalContext.current
    return remember {
        runCatching { Settings.Global.getFloat(context.contentResolver, Settings.Global.ANIMATOR_DURATION_SCALE, 1f) }.getOrDefault(1f) > 0f
    }
}

/** Zippy standing on a soft floor shadow, hovering slowly. Changing the mood cross-fades. */
@Composable
fun Mascot(mood: Mood, size: Dp, modifier: Modifier = Modifier, description: String? = null) {
    // Read only inside graphicsLayer, so the hover redraws one layer and never recomposes the screen.
    val hover: State<Float> = if (animationsOn()) {
        rememberInfiniteTransition(label = "hover").animateFloat(4f, -4f, infiniteRepeatable(tween(1700), RepeatMode.Reverse), label = "y")
    } else {
        remember { mutableFloatStateOf(0f) }
    }
    val px = with(LocalDensity.current) { 1.dp.toPx() }
    Box(modifier.size(size), contentAlignment = Alignment.TopCenter) {
        Canvas(Modifier.size(size)) {
            val w = this.size.width * 0.5f
            val h = this.size.height * 0.08f
            val center = Offset(this.size.width / 2, this.size.height - h / 2)
            drawOval(
                Brush.radialGradient(listOf(Color(0x30000000), Color.Transparent), center = center, radius = w / 2),
                topLeft = Offset(center.x - w / 2, center.y - h / 2), size = Size(w, h),
            )
        }
        Crossfade(mood, label = "mood") { m ->
            Image(
                painterResource(m.res), contentDescription = description,
                modifier = Modifier.size(size * 0.94f).graphicsLayer { translationY = hover.value * px },
            )
        }
    }
}

// ───────────── surfaces ─────────────

@Composable
fun Card(modifier: Modifier = Modifier, padding: PaddingValues = PaddingValues(18.dp), radius: Dp = 20.dp, content: @Composable ColumnScope.() -> Unit) {
    Column(
        modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(radius))
            .background(LocalPalette.current.card)
            .padding(padding),
        content = content,
    )
}

/** A rounded list: rows split by dividers that start after the icon, like Settings. */
@Composable
fun Group(modifier: Modifier = Modifier, content: @Composable ColumnScope.() -> Unit) =
    Card(modifier, PaddingValues(0.dp), radius = 18.dp, content = content)

@Composable
fun InsetDivider(start: Dp = 66.dp) {
    Box(Modifier.fillMaxWidth().padding(start = start).height(1.dp).background(LocalPalette.current.hairline))
}

@Composable
fun Hairline() {
    Box(Modifier.fillMaxWidth().padding(vertical = 14.dp).height(1.dp).background(LocalPalette.current.hairline))
}

// ───────────── type ─────────────

@Composable
fun LargeTitle(text: String, subtitle: String? = null) {
    Column(Modifier.padding(start = 4.dp, end = 4.dp, top = 14.dp, bottom = 8.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(text, style = MaterialTheme.typography.displaySmall)
        if (subtitle != null) Secondary(subtitle)
    }
}

/** Small header above a group: "Your PC", "Needs a look". */
@Composable
fun SectionLabel(text: String, trailing: (@Composable () -> Unit)? = null) {
    Row(Modifier.fillMaxWidth().padding(start = 4.dp, top = 22.dp, bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(text, Modifier.weight(1f), style = MaterialTheme.typography.labelMedium, color = LocalPalette.current.secondary)
        trailing?.invoke()
    }
}

/** Bigger header for a list section: "Recent". */
@Composable
fun SectionTitle(text: String, trailing: (@Composable () -> Unit)? = null) {
    Row(Modifier.fillMaxWidth().padding(start = 4.dp, top = 24.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(text, Modifier.weight(1f), fontSize = 20.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.3).sp)
        trailing?.invoke()
    }
}

@Composable
fun Secondary(text: String, modifier: Modifier = Modifier, center: Boolean = false, size: Int = 14, color: Color? = null, maxLines: Int = Int.MAX_VALUE) {
    Text(text, modifier = modifier, color = color ?: LocalPalette.current.secondary, fontSize = size.sp,
        textAlign = if (center) TextAlign.Center else null, lineHeight = (size + 6).sp, maxLines = maxLines, overflow = TextOverflow.Ellipsis)
}

// ───────────── buttons ─────────────

@Composable
private fun pressScale(interaction: MutableInteractionSource): Float {
    val pressed by interaction.collectIsPressedAsState()
    return animateFloatAsState(if (pressed) 0.97f else 1f, tween(120), label = "press").value
}

/** The one main action on a screen: amber pill with ink text. */
@Composable
fun PrimaryButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, icon: ImageVector? = null, onClick: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    val scale = pressScale(interaction)
    Row(
        modifier
            .fillMaxWidth()
            .height(52.dp)
            .graphicsLayer { scaleX = scale; scaleY = scale }
            .alpha(if (enabled) 1f else 0.45f)
            .clip(RoundedCornerShape(26.dp))
            .background(Amber)
            .clickable(interaction, null, enabled = enabled, role = Role.Button, onClick = onClick),
        horizontalArrangement = Arrangement.Center,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (icon != null) {
            Icon(icon, null, Modifier.size(18.dp), tint = Ink)
            Spacer(Modifier.width(8.dp))
        }
        Text(text, color = Ink, fontWeight = FontWeight.SemiBold, fontSize = 16.sp)
    }
}

/** A second action next to the primary one. */
@Composable
fun SecondaryButton(text: String, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    val scale = pressScale(interaction)
    Box(
        modifier
            .fillMaxWidth()
            .height(52.dp)
            .graphicsLayer { scaleX = scale; scaleY = scale }
            .clip(RoundedCornerShape(26.dp))
            .background(LocalPalette.current.card)
            .clickable(interaction, null, role = Role.Button, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, fontWeight = FontWeight.SemiBold, fontSize = 16.sp)
    }
}

/** Round icon button the same height as the primary one. */
@Composable
fun RoundButton(icon: ImageVector, description: String, onClick: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    val scale = pressScale(interaction)
    Box(
        Modifier
            .size(52.dp)
            .graphicsLayer { scaleX = scale; scaleY = scale }
            .clip(CircleShape)
            .background(LocalPalette.current.card)
            .clickable(interaction, null, role = Role.Button, onClickLabel = description, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(icon, description, Modifier.size(22.dp), tint = LocalPalette.current.text)
    }
}

/** Text button in the accent color. */
@Composable
fun QuietButton(text: String, modifier: Modifier = Modifier, color: Color? = null, onClick: () -> Unit) {
    Box(
        modifier
            .heightIn(min = 44.dp)
            .clip(RoundedCornerShape(12.dp))
            .clickable(role = Role.Button, onClick = onClick)
            .padding(horizontal = 12.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, color = color ?: LocalPalette.current.amberText, fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
    }
}

/** Small pill inside a row: Review, Save. */
@Composable
fun PillButton(text: String, onClick: () -> Unit) {
    Box(
        Modifier
            .heightIn(min = 32.dp)
            .clip(RoundedCornerShape(16.dp))
            .background(LocalPalette.current.raised)
            .clickable(role = Role.Button, onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 7.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
    }
}

// ───────────── small parts ─────────────

data class TileLook(val icon: ImageVector, val tint: Color, val ink: Color)

@Composable
fun tileFor(category: FileCategory?, flagged: Boolean = false): TileLook {
    val p = LocalPalette.current
    return when {
        flagged -> TileLook(Icons.Warning, p.warnTint, p.amberText)
        category == FileCategory.IMAGE -> TileLook(Icons.Image, p.photoTint, p.photoInk)
        category == FileCategory.VIDEO -> TileLook(Icons.Video, p.videoTint, p.videoInk)
        category == FileCategory.DOCUMENT -> TileLook(Icons.Document, p.docTint, p.docInk)
        else -> TileLook(Icons.Document, p.neutralTint, p.neutralInk)
    }
}

/** The one category shared by every name, or null when they differ. */
fun commonCategory(names: List<String>): FileCategory? = names.map { FileTypes.categoryOf(it) }.distinct().singleOrNull()

@Composable
fun Tile(look: TileLook, size: Dp = 40.dp) {
    Box(Modifier.size(size).clip(RoundedCornerShape(size * 0.27f)).background(look.tint), contentAlignment = Alignment.Center) {
        Icon(look.icon, null, Modifier.size(size * 0.5f), tint = look.ink)
    }
}

@Composable
fun Glyph(icon: ImageVector, size: Dp = 44.dp, tint: Color? = null) {
    val p = LocalPalette.current
    Box(Modifier.size(size).clip(RoundedCornerShape(size * 0.27f)).background(p.raised), contentAlignment = Alignment.Center) {
        Icon(icon, null, Modifier.size(size * 0.5f), tint = tint ?: p.text)
    }
}

/** A status dot; with a halo when the link is live. */
@Composable
fun Dot(color: Color, halo: Boolean = false) {
    Box(Modifier.size(14.dp), contentAlignment = Alignment.Center) {
        if (halo) Box(Modifier.size(14.dp).clip(CircleShape).background(color.copy(alpha = 0.2f)))
        Box(Modifier.size(8.dp).clip(CircleShape).background(color))
    }
}

@Composable
fun StatusChip(color: Color, text: String, halo: Boolean = false) {
    Row(
        Modifier.clip(RoundedCornerShape(15.dp)).background(LocalPalette.current.raised).padding(start = 10.dp, end = 12.dp, top = 6.dp, bottom = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Dot(color, halo)
        Spacer(Modifier.width(6.dp))
        Text(text, fontSize = 13.sp, fontWeight = FontWeight.Medium)
    }
}

@Composable
fun SwitchRow(title: String, detail: String?, checked: Boolean, onChange: (Boolean) -> Unit) {
    val p = LocalPalette.current
    Row(
        Modifier.fillMaxWidth().clickable(role = Role.Switch) { onChange(!checked) }.padding(vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.Medium, fontSize = 16.sp)
            if (detail != null) {
                Spacer(Modifier.height(3.dp))
                Secondary(detail, size = 13)
            }
        }
        Spacer(Modifier.width(14.dp))
        Switch(
            checked = checked, onCheckedChange = onChange,
            // An empty thumb keeps it full size when off, like an iOS switch.
            thumbContent = { Box(Modifier.size(SwitchDefaults.IconSize)) },
            colors = SwitchDefaults.colors(
                checkedTrackColor = Verified, checkedThumbColor = Color.White, checkedBorderColor = Color.Transparent,
                uncheckedTrackColor = p.switchOff, uncheckedThumbColor = Color.White, uncheckedBorderColor = Color.Transparent,
            ),
        )
    }
}

/** Thin ink bar; pulses when there's no fraction yet. */
@Composable
fun Bar(fraction: Float?, modifier: Modifier = Modifier) {
    val p = LocalPalette.current
    val shape = RoundedCornerShape(2.dp)
    if (fraction == null) {
        LinearProgressIndicator(modifier.fillMaxWidth().height(4.dp).clip(shape), color = p.text, trackColor = p.track)
    } else {
        LinearProgressIndicator(progress = { fraction }, modifier = modifier.fillMaxWidth().height(4.dp).clip(shape),
            color = p.text, trackColor = p.track, drawStopIndicator = {}, gapSize = 0.dp)
    }
}

/** One line in a Group: tile, two lines of text, something on the right. */
@Composable
fun ListRow(
    look: TileLook,
    title: String,
    modifier: Modifier = Modifier,
    subtitle: (@Composable () -> Unit)? = null,
    trailing: (@Composable RowScope.() -> Unit)? = null,
) {
    Row(modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
        Tile(look)
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.Medium, fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
            if (subtitle != null) {
                Spacer(Modifier.height(3.dp))
                subtitle()
            }
        }
        if (trailing != null) {
            Spacer(Modifier.width(10.dp))
            trailing()
        }
    }
}

@Composable
fun Badge(text: String, color: Color) {
    Text(text, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = color)
}
