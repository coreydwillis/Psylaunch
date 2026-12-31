// swift-tools-version: 5.10
import PackageDescription

let package = Package(
    name: "Psylaunch",
    platforms: [
        .macOS(.v14),
    ],
    products: [
        .library(name: "PsylaunchCore", targets: ["PsylaunchCore"]),
    ],
    targets: [
        .target(
            name: "PsylaunchCore",
            path: "Sources/PsylaunchCore"
        ),
        .testTarget(
            name: "PsylaunchCoreTests",
            dependencies: ["PsylaunchCore"],
            path: "Tests/PsylaunchCoreTests"
        ),
    ]
)
