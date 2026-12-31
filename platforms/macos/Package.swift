// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "Psylaunch",
    platforms: [
        .macOS(.v14),
    ],
    products: [
        .library(name: "PsylaunchCore", targets: ["PsylaunchCore"]),
        .executable(name: "PsylaunchMac", targets: ["PsylaunchMac"]),
    ],
    targets: [
        .target(
            name: "PsylaunchCore",
            path: "Sources/PsylaunchCore"
        ),
        .executableTarget(
            name: "PsylaunchMac",
            dependencies: ["PsylaunchCore"],
            path: "Sources/PsylaunchMac"
        ),
        .testTarget(
            name: "PsylaunchCoreTests",
            dependencies: ["PsylaunchCore"],
            path: "Tests/PsylaunchCoreTests"
        ),
    ]
)
