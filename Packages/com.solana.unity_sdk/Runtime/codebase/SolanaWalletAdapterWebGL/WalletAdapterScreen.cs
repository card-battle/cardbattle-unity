using UnityEngine;
using System;
using System.Collections.Generic;

// ReSharper disable once CheckNamespace

namespace Solana.Unity.SDK
{
   
    public class WalletAdapterScreen: MonoBehaviour
    {
        public GameObject buttonPrefab;
        public RectTransform viewPortContent;
        public Action<string> OnSelectedAction;

        private HashSet<string> _addedWallets = new();


        private void OnEnable()
        {
            UpdateWalletAdapterButtons();
        }

        private void _createWalletAdapterButton(SolanaWalletAdapterWebGL.WalletSpecs wallet)
        {
            var g = Instantiate(buttonPrefab, viewPortContent);
            var walletButton = g.GetComponent<WalletAdapterButton>();
            walletButton.SetData(wallet, walletName => OnSelectedAction?.Invoke(walletName));
        }
        private void UpdateWalletAdapterButtons()
         {
             foreach (var wallet in SolanaWalletAdapterWebGL.Wallets)
             {
                 if (_addedWallets.Contains(wallet.name))
                 {
                     continue;  
                 }
                 _addedWallets.Add(wallet.name);
                 _createWalletAdapterButton(wallet);
             }
         }
         
         public void OnClose()
         {
             gameObject.SetActive(false);
         }

    }
}