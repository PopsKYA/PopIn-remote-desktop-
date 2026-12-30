# PopIn on an iPhone or iPad

There is no PopIn app for iPhone yet. You use PopIn in **Safari**, and you can put it on your Home Screen so it opens like an app.

Prefer pictures? Open the [iPhone picture guide](PopIn%20iPhone%20Guide.pdf).

This has not been tried on a real iPhone yet. The steps below are how it is built to work. It needs iOS 16 or newer.

## What you need

- **Your address.** On the admin PC, open the PopIn admin page and go to **Users**. It is the address under "PCs at other houses, and your phone". It starts with `https://`.
- **Your admin username and password.**
- **An authenticator app** on the iPhone, such as Google or Microsoft Authenticator. Both are free.
- **The admin PC switched on**, with PopIn and Tailscale running.

## Put PopIn on the Home Screen

1. Open **Safari** and type your address.
2. Tap **Share**, then **Add to Home Screen**.
3. Open PopIn from its new icon. Always use the icon from now on.

The icon counts as its own device, and Safari can forget its approval after a week. If you signed in in Safari before, you sign in once more from the icon.

## Sign in

1. Type your admin username and password, and the 6 numbers from your authenticator app.
2. The first time, the iPhone waits and shows its number.
3. On the admin PC, open the admin page, go to **Devices**, check the number and press **Approve**. You only do this once.

You sign in again after 12 hours.

## Connect to a PC

1. Press **Connect** next to the PC.
2. Type the access password for that PC and press **Open this PC**.
3. Tap the small round button to bring out the other buttons. You can drag it anywhere.
4. To finish, tap the round button and press **Disconnect**.

Turn the iPhone sideways for a bigger picture.

## Mouse and keyboard

| To do this | Do this |
|---|---|
| Click | Tap |
| Move the arrow | Slide one finger |
| Double-click | Tap twice |
| Right-click | Press and hold, then let go |
| Drag something | Press and hold, then slide |
| Scroll | Slide two fingers |
| Zoom in | Spread two fingers |
| Type | Press **Keyboard** |
| Send or get a file | Press **Files** |

## When you leave PopIn

An iPhone stops a web page as soon as you leave it. So:

- **Switching apps or locking the iPhone cuts the connection.** When you come back, PopIn gets back to the PC by itself, without the access password. If the iPhone closed the page in the meantime, press **Connect** and type the access password again.
- **Files do not send in the background.** Keep PopIn open on the screen until a file is done. A file that was cut off starts again from the beginning.
- **Files you get from a PC** are saved by Safari. Look in the **Files** app, under **Downloads**.
- **20 minutes without use** ends the session, the same as everywhere.

## Why there is no app yet

A real iPhone app cannot be built on a Windows PC. It needs:

- a Mac with Xcode, which is free
- Apple's developer program, about $99 a year, to keep the app on an iPhone for more than 7 days

When that is decided, the app goes in this folder.

## If something is wrong

| Problem | What to do |
|---|---|
| Safari cannot open the address | Check that the admin PC is on and Tailscale is connected on it. |
| Your 6 numbers are refused | Wait for new ones. Each code works only once. |
| The PC shows as offline | It is off, asleep or has no internet. |
| It keeps waiting for approval | Approve the iPhone on the admin PC, under **Devices**. |
