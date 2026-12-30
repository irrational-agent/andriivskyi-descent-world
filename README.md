# Andriivskyi Descent, a VRChat world

[Українською](README.uk.md)

![St Andrew's Church on its hill above a fence with paintings](docs/church.jpg)

This is the Unity project of a VRChat world that shows the upper part of Andriivskyi Descent in Kyiv: St Andrew's Church on its
hill, the square in front of it, the start of the street with its houses and souvenir stalls, the alley with paintings, and
Starokyivska Hill with the National Museum of the History of Ukraine. The world is for a walk and a rest: you can
look around, sit on the benches and listen to the city.

![The paved street goes down between a yellow house and a wall with a mural](docs/street.jpg)

[Open the world in VRChat](https://vrchat.com/home/world/wrld_7af96a75-3bf8-4a5a-b30b-e1440121cf1c). It works on a PC, on the desktop and in VR. There is no version for Quest or phones.

## Found a mistake?

Please [open an issue](../../issues/new/choose). Tell us where in the world it is and add a screenshot. If you know how the place looks
in reality, a link to a photo or a video helps a lot.

You can also report a problem without a GitHub account, with the program at [bugs.irrational-agent.dev](https://bugs.irrational-agent.dev).

## Opening the project

You need:

- Windows and a PC with a graphics card that runs VRChat well
- 16 GB of memory
- about 20 GB of free disk space
- [Git](https://git-scm.com) and the [VRChat Creator Companion](https://vcc.docs.vrchat.com), which also installs Unity 2022.3.22f1

Then:

1. Clone this repository. It takes about 3 GB to download.
2. Download `baked-data.zip` from the [latest release](../../releases/latest) and unpack it into the folder of the project, so that its `Assets`
   and `_Descent` folders join the ones that are already there. Do this before you start Unity. The archive holds the baked light, the simplified distant
   copies of the houses and other files that take hours to compute.
3. In the Creator Companion, choose "Add Existing Project" and select the folder. The Creator Companion downloads the VRChat packages.
4. Open the project. The first start takes a quarter of an hour or longer, because Unity prepares every model and texture.
5. Open the scene `Assets/Descent/Scenes/Descent.unity` and press Play to walk around.

If the houses look flat and dark, or Unity shows a message about missing baked data, repeat step 2 with Unity closed.

## Making your own version

The scene is linked to our world on VRChat, so you cannot upload it as it is. Select the object `VRCWorld` in the scene, find the component
"VRC Pipeline Manager" and press "Detach". After that the VRChat SDK creates a new world on your account. Please read [LICENSE.md](LICENSE.md) and
[CREDITS.md](CREDITS.md) first: they say what you may do and whom you have to name.

## Helping

Corrections and new details are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how the scene is put together and how to send a change.

## What is where

| Folder | What is in it |
|---|---|
| `Assets/Descent/Scenes` | the scene |
| `Assets/Descent/Models`, `Textures`, `Materials`, `Audio`, `Sky` | everything you see and hear |
| `Assets/Descent/Shaders` | shaders for stone, leaves, cloth, glass and sun rays |
| `Assets/Descent/Udon` | the scripts that run in VRChat: birds, walking speed, drawing only what can be seen |
| `Assets/Descent/Editor` | the scripts that build the scene inside Unity |
| `_Descent` | the data these scripts read: where each thing stands, what each material is made of, light and look |

This is a fan project. It is not connected with VRChat Inc., St Andrew's Church or the museum.
