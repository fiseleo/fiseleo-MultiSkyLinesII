const path = require("path");
const webpack = require("webpack");
const TerserPlugin = require("terser-webpack-plugin");
const mod = require("./mod.json");

const BANNER = `Cities: Skylines II UI Module

Id: ${mod.id}
Author: ${mod.author}
Version: ${mod.version}
Dependencies: ${Array.isArray(mod.dependencies) ? mod.dependencies.join(",") : ""}`;

const userDataPath = process.env.CSII_USERDATAPATH;
if (!userDataPath) {
  throw new Error("CSII_USERDATAPATH is not set.");
}

module.exports = {
  mode: "production",
  entry: {
    [mod.id]: path.resolve(__dirname, "src/index.js")
  },
  output: {
    path: path.resolve(userDataPath, "Mods", mod.id),
    filename: "[name].mjs",
    library: {
      type: "module"
    },
    publicPath: "coui://ui-mods/"
  },
  experiments: {
    outputModule: true
  },
  module: {
    rules: [
      {
        test: /\.svg$/i,
        type: "asset/inline"
      }
    ]
  },
  externalsType: "window",
  externals: {
    react: "React",
    "react-dom": "ReactDOM",
    "cs2/modding": "cs2/modding",
    "cs2/api": "cs2/api",
    "cs2/bindings": "cs2/bindings",
    "cs2/l10n": "cs2/l10n",
    "cs2/ui": "cs2/ui",
    "cs2/input": "cs2/input",
    "cs2/utils": "cs2/utils",
    "cohtml/cohtml": "cohtml/cohtml"
  },
  plugins: [
    new webpack.BannerPlugin({
      banner: BANNER,
      raw: false,
      entryOnly: true
    })
  ],
  optimization: {
    minimizer: [
      new TerserPlugin({
        extractComments: false,
        terserOptions: {
          format: {
            comments: /^!/
          }
        }
      })
    ]
  }
};
