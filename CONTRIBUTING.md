# How to help

A report about a mistake is already a big help. If you want to correct something yourself, read on.

If your idea is big, for example a new building or a changed layout of the square, please open an issue first. Then we can agree on it
before you spend your time.

## The scene is built from files

The scene is not edited by hand. Scripts build it from text files, so a change made only in the scene disappears when the scene is built the next time.

| To change | Edit | Then choose in the menu of Unity |
|---|---|---|
| where a thing stands | `_Descent/placements.d/*.json` | Descent > Selected > Build Their Groups |
| the colour or texture of a surface | `_Descent/materials.d/*.json` | Descent > Build Material Library |
| the invisible places where people sit on benches and chairs | `_Descent/seats.d/*.json` | Descent > Build Seats |
| a sound | `_Descent/audio.json` | Descent > Build Audio |
| a model or a texture | the file in `Assets/Descent/Models` or `Assets/Descent/Textures` | nothing, Unity imports it again |

To move a thing:

1. Move it in the scene with the usual tools of Unity. Many things have a soft dark patch on the ground under them. It is a separate object with the same name and
   `Contact_` in front. Select both and move them together.
2. Keep it selected and choose Descent > Selected > Copy As Placements. This copies its new position, and the Console names the file it belongs to.
3. For each copied line, find the entry with the same name in the file and the group that the Console names. Replace all of it, from `{` to `}`, with the copied line.
   If a comma followed the old entry, keep this one comma.
4. Choose Descent > Selected > Build Their Groups and check the result.
5. If people can sit on the thing, correct its sitting places in `_Descent/seats.d` too and choose Descent > Build Seats. Their names are similar, but not always the same.
   There `pos` is the middle of the seat in the scene, and `yaw` is the direction in which the person looks (0 is north, 90 is east). Change them by as much as the thing
   has moved and turned in the scene. Do not copy the height from `placements.d`, because there it may be counted from the ground.

The light of the things you have built anew will look wrong, because light is computed for the whole scene at once. That is expected. We compute it again
before the next version of the world, so you do not need to do it.

## Sending a change

1. Fork the repository and make a branch.
2. Commit the files you have edited: text files, models, textures and scripts. Please leave out `Descent.unity`, the `.mat` files that the menu has
   rewritten and the folders `Assets/SerializedUdonPrograms`, `ProjectSettings` and `Packages`. Unity and the VRChat SDK change them by themselves, and we build the scene and the materials again from your files.
3. Open a pull request. Describe what was wrong and add a picture before and after.

We look closely at changes to scripts, because scripts of a Unity project run on the computer of everyone who opens it.

## What can be added

- Everything must be your own work or have a licence that allows it here. For textures and sounds from libraries, only CC0 is accepted. Write the source into [CREDITS.md](CREDITS.md).
- Photos of other people, frames of videos and pictures from map services must not go into textures. You can use them to look at and to compare.
- No real trademarks and no copies of real paintings.
- The world shows the street as it is in our years. A photo or a video from 2023 or later is the best proof of how a place looks.
- The world has to stay fast. As a guide, a thing that is held in the hand has up to 2,000 triangles, a bench or a stall up to 10,000.

By sending a change you agree that it is published under the licences of this repository.

## Computing the baked data

Only those who prepare a new version of the world need this. The menu Descent > Bake has five steps that run in the order of their numbers.
Together they take about two hours on a strong graphics card. Wait until a step has finished before you start the next one: the Console says when it is done.

If you have changed the shape of the ground, also choose Descent > Look > Bake Ground Height Map after step 1.

Step 4 uses a small program that is in the repository only as source code. Install [Rust](https://rustup.rs) and run `cargo build --release` in the folder
`_Descent/tools/farsimp` once before the first bake.

Without fresh baked data the project still opens and the world can still be built: things that have changed are then drawn in a slower way, and Unity shows a warning.
