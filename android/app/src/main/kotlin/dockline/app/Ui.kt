package dockline.app

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.vector.PathParser
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** What the screen shows; the activity refreshes it every second. */
data class UiState(
    val paired: Boolean = false,
    val connected: Boolean = false,
    val relayed: Boolean = false,
    val address: String = "",
    val phone: Boolean = false,
    val notifications: Boolean = false,
    val battery: Boolean = false,
    /** Null when this edition does not have the feature. */
    val dimming: Boolean? = null,
    val control: Boolean? = null,
    val crash: Boolean = false,
)

enum class UiAction { Phone, Notifications, Battery, Share, Clipboard, Pair, Forget, Details, Crash, SendFile, Dimming, ControlOn, ControlOff }

private class Palette(
    val bg: Color, val card: Color, val ink: Color, val mute: Color, val line: Color,
    val acc: Color, val on: Color, val tint: Color, val hot: Color,
)

private val light = Palette(
    Color(0xFFEEF2F5), Color.White, Color(0xFF0E1726), Color(0xFF4E5B72), Color(0xFFDDE3EA),
    Color(0xFF0B6E6E), Color.White, Color(0xFFDDF1EF), Color(0xFFB42318)
)
private val dark = Palette(
    Color(0xFF0A0F17), Color(0xFF131B27), Color(0xFFEAF0F7), Color(0xFFA3B1C6), Color(0xFF243044),
    Color(0xFF4FD1C5), Color(0xFF06201E), Color(0xFF12312F), Color(0xFFFF8A80)
)
private val LocalPalette = staticCompositionLocalOf { light }

private val manrope = FontFamily(
    Font(R.font.manrope_regular, FontWeight.Normal), Font(R.font.manrope_semibold, FontWeight.SemiBold),
    Font(R.font.manrope_bold, FontWeight.Bold), Font(R.font.manrope_extrabold, FontWeight.ExtraBold)
)

private const val SCREEN_ICON = "M8 2h8a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2zM11 18h2"
private const val CLIP_ICON = "M9 4h6v3H9zM7 5H5v16h14V5h-2"
private const val QR_ICON = "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h2v2h-2zM18 18h2v2h-2z"
private const val HOME_ICON = "M4 11l8-7 8 7v9H4z"
private const val SETTINGS_ICON = "M4 7h10M18 7h2M4 17h4M12 17h8M16 5v4M10 15v4"

@Composable
private fun Icon(data: String, color: Color, side: Int = 20) {
    val path = remember(data) { PathParser().parsePathString(data).toPath() }
    Canvas(Modifier.size(side.dp)) {
        scale(size.width / 24f, pivot = Offset.Zero) {
            drawPath(path, color, style = Stroke(1.8f, cap = StrokeCap.Round, join = StrokeJoin.Round))
        }
    }
}

private fun style(size: Int, weight: FontWeight, color: Color) =
    TextStyle(fontFamily = manrope, fontSize = size.sp, fontWeight = weight, color = color)

@Composable
fun DocklineScreen(state: UiState, initialTab: Int = 0, act: (UiAction) -> Unit) {
    val night = isSystemInDarkTheme()
    val colors = if (night) dark else light
    val scheme = if (night) darkColorScheme(primary = colors.acc, onPrimary = colors.on)
    else lightColorScheme(primary = colors.acc, onPrimary = colors.on)
    var tab by rememberSaveable { mutableStateOf(initialTab) }
    MaterialTheme(colorScheme = scheme) {
        CompositionLocalProvider(LocalPalette provides colors) {
            Column(Modifier.fillMaxSize().background(colors.bg)) {
                Column(Modifier.weight(1f).statusBarsPadding()) {
                    Row(Modifier.padding(20.dp, 14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Logo()
                        Text("Dockline", Modifier.padding(start = 10.dp), style = style(19, FontWeight.ExtraBold, colors.ink))
                    }
                    Column(
                        Modifier.weight(1f).verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 16.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)
                    ) { if (tab == 0) Home(state, act) else SettingsTab(state, act) }
                }
                Row(
                    Modifier.fillMaxWidth().background(colors.card).navigationBarsPadding().padding(20.dp, 10.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    listOf("Accueil" to HOME_ICON, "Réglages" to SETTINGS_ICON).forEachIndexed { index, (label, icon) ->
                        Box(
                            Modifier.weight(1f).height(56.dp).clip(RoundedCornerShape(16.dp))
                                .background(if (tab == index) colors.tint else Color.Transparent)
                                .selectable(selected = tab == index) { tab = index },
                            contentAlignment = Alignment.Center
                        ) {
                            val tint = if (tab == index) colors.ink else colors.mute
                            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                Icon(icon, tint)
                                Text(label, style = style(12, FontWeight.ExtraBold, tint))
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun Logo() {
    val colors = LocalPalette.current
    Canvas(Modifier.size(32.dp).clip(RoundedCornerShape(10.dp)).background(colors.acc)) {
        val k = size.width / 30f
        val path = Path().apply { moveTo(9 * k, 19 * k); cubicTo(13 * k, 19 * k, 17 * k, 11 * k, 21 * k, 11 * k) }
        drawPath(path, colors.on, style = Stroke(2.4f * k, cap = StrokeCap.Round))
        drawCircle(colors.on, 3.2f * k, Offset(9 * k, 19 * k))
        drawCircle(colors.on, 3.2f * k, Offset(21 * k, 11 * k))
    }
}

private fun Modifier.card(colors: Palette, radius: Int = 18) =
    clip(RoundedCornerShape(radius.dp)).background(colors.card).border(1.dp, colors.line, RoundedCornerShape(radius.dp))

@Composable
private fun ColumnScope.Home(state: UiState, act: (UiAction) -> Unit) {
    val colors = LocalPalette.current
    Column(Modifier.fillMaxWidth().card(colors, 24).padding(20.dp, 24.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        val title = when {
            !state.paired -> "Aucun PC associé"
            state.connected -> "Connecté"
            else -> "En attente du PC"
        }
        Text(title, style = style(28, FontWeight.ExtraBold, colors.ink), textAlign = TextAlign.Center)
        Row(Modifier.fillMaxWidth().padding(vertical = 14.dp), verticalAlignment = Alignment.CenterVertically) {
            Text("Ton téléphone", style = style(12, FontWeight.Bold, colors.ink))
            val line = if (state.connected) colors.acc else colors.line
            Canvas(Modifier.weight(1f).height(8.dp).padding(horizontal = 8.dp)) {
                val y = size.height / 2
                drawLine(line, Offset(0f, y), Offset(size.width, y), 2.dp.toPx())
                drawCircle(line, y, Offset(y, y))
                drawCircle(line, y, Offset(size.width - y, y))
            }
            Text("PC", style = style(12, FontWeight.Bold, colors.ink))
        }
        val detail = when {
            !state.paired -> "Affiche le QR code dans Dockline sur le PC, puis scanne-le."
            !state.connected -> "Ouvre Dockline sur le PC." +
                if (state.address.isNotEmpty()) "\nAdresse Wi-Fi : ${state.address}" else ""
            state.relayed -> "Par le relais chiffré"
            else -> "Par le Wi-Fi"
        }
        Text(detail, style = style(13, FontWeight.Normal, colors.mute), textAlign = TextAlign.Center)
    }
    if (state.paired) {
        Action("Partager l'écran", Flavor.SHARE_HINT, SCREEN_ICON) { act(UiAction.Share) }
        Action("Envoyer le presse-papiers", "Envoyer le texte copié au PC", CLIP_ICON) { act(UiAction.Clipboard) }
        Action("Envoyer un fichier", "Photo ou document, vers le PC", CLIP_ICON) { act(UiAction.SendFile) }
    }
    Action(if (state.paired) "Associer un autre PC" else "Associer un PC", "Scanner son QR code", QR_ICON) { act(UiAction.Pair) }
    if (!state.phone || !state.notifications || !state.battery) {
        Text("Des autorisations manquent : ouvre l'onglet Réglages.", style = style(13, FontWeight.Bold, colors.hot))
    }
}

@Composable
private fun Action(label: String, sub: String, icon: String, run: () -> Unit) {
    val colors = LocalPalette.current
    Row(
        Modifier.fillMaxWidth().card(colors).clickable(onClick = run).heightIn(min = 68.dp).padding(16.dp, 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(Modifier.size(42.dp).clip(RoundedCornerShape(14.dp)).background(colors.tint), contentAlignment = Alignment.Center) {
            Icon(icon, colors.acc, 22)
        }
        Column(Modifier.padding(start = 14.dp)) {
            Text(label, style = style(15, FontWeight.ExtraBold, colors.ink))
            Text(sub, style = style(13, FontWeight.Normal, colors.mute))
        }
    }
}

@Composable
private fun ColumnScope.SettingsTab(state: UiState, act: (UiAction) -> Unit) {
    Group("Autorisations") {
        Setting("SMS, contacts, appels", "Messages, appels et caméra", state.phone) { act(UiAction.Phone) }
        Setting("Notifications", "Les voir sur le PC", state.notifications) { act(UiAction.Notifications) }
        Setting("Batterie sans limite", Flavor.BATTERY_HINT, state.battery, "Ouvrir") { act(UiAction.Battery) }
    }
    if (state.control != null) Group("Écran") {
        Setting("Assombrir en partage", "Luminosité au minimum", state.dimming == true) { act(UiAction.Dimming) }
        if (state.control) Setting("Contrôle depuis le PC", "Coupe-le avant ta banque", false, "Couper") { act(UiAction.ControlOff) }
        else Setting("Contrôle depuis le PC", "Service d'accessibilité", false, "Activer") { act(UiAction.ControlOn) }
    }
    Group("Appareil") {
        if (state.paired) Setting("PC associé", "Oublier ce PC", false, "Oublier") { act(UiAction.Forget) }
        Setting("Paramètres restreints", "Si une option est grisée", false, "Ouvrir") { act(UiAction.Details) }
        if (state.crash) Setting("Dernier plantage", "Copier le rapport", false, "Copier") { act(UiAction.Crash) }
    }
}

@Composable
private fun Group(title: String, rows: @Composable ColumnScope.() -> Unit) {
    val colors = LocalPalette.current
    Text(title, style = style(13, FontWeight.ExtraBold, colors.mute))
    Column(Modifier.fillMaxWidth().card(colors), content = rows)
}

@Composable
private fun Setting(label: String, sub: String, done: Boolean, button: String = "Autoriser", run: () -> Unit) {
    val colors = LocalPalette.current
    Row(
        Modifier.fillMaxWidth().heightIn(min = 66.dp).padding(16.dp, 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Column(Modifier.weight(1f)) {
            Text(label, style = style(14, FontWeight.ExtraBold, colors.ink))
            Text(sub, style = style(12, FontWeight.Normal, colors.mute))
        }
        Spacer(Modifier.width(10.dp))
        if (done) Text("Activé", style = style(13, FontWeight.ExtraBold, colors.acc))
        else Button(
            onClick = run, shape = RoundedCornerShape(12.dp),
            colors = ButtonDefaults.buttonColors(containerColor = colors.acc, contentColor = colors.on)
        ) { Text(button, style = style(13, FontWeight.ExtraBold, colors.on)) }
    }
}
