plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

val signing = System.getenv("DOCKLINE_KEYSTORE")

android {
    namespace = "dockline.app"
    compileSdk = 35
    defaultConfig {
        applicationId = "io.github.noxatlas.dockline"
        minSdk = 33
        targetSdk = 35
        versionCode = 4
        versionName = "0.2.0"
    }
    if (signing != null) signingConfigs.create("release") {
        storeFile = file(signing)
        storePassword = System.getenv("DOCKLINE_KEYSTORE_PASSWORD")
        keyAlias = "dockline"
        keyPassword = System.getenv("DOCKLINE_KEYSTORE_PASSWORD")
    }
    buildTypes.getByName("release") {
        isMinifyEnabled = false
        signingConfig = signingConfigs.findByName("release")
    }
    compileOptions { sourceCompatibility = JavaVersion.VERSION_17; targetCompatibility = JavaVersion.VERSION_17 }
    kotlinOptions { jvmTarget = "17" }
}

dependencies {
    implementation(project(":core"))
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    implementation("com.journeyapps:zxing-android-embedded:4.3.0")
    // The scanner screen needs it and does not declare it.
    implementation("androidx.core:core:1.13.1")
}
