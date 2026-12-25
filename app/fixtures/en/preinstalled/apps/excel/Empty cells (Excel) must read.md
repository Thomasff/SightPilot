Empty cell (like K20): click its address, it takes one step
Excel puts only cells with content into the interface information, so empty cells such as G1 and K20 are not in the list. Just write {"do":"click","target":"K20"}, and the program jumps there through the Name Box.
- Don't click the Name Box, type the address and press Enter yourself. That takes three or four more steps.
- Once the cell is selected, type the content directly. For bold or a fill color too, select it this way first, then go on.
- Double-clicking an empty cell works as well: it is selected and opened for editing.
